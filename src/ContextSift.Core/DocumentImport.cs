using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ContextSift.Core;

public sealed record PdfText(string? Title, IReadOnlyList<string> Pages, IReadOnlyList<int>? SuspectPages = null);
public delegate Task<PdfText> PdfReader(byte[] data, CancellationToken cancellationToken);

public static class DocumentImport
{
    public const int MaxFileBytes = 50 * 1024 * 1024;
    private const int MaxTextLength = 5_000_000;
    private static readonly XNamespace Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly Regex Atx = new(@"^\s{0,3}#{1,6}\s+(.+?)(?:\s+#+)?$");
    private static readonly Regex ListLine = new(@"^(?:[-+*•]|\d+[.)])\s+");
    private static readonly Regex TableRule = new(@"^\s*\|?\s*:?-{3,}:?\s*(?:\|\s*:?-{3,}:?\s*)+\|?\s*$");
    private static readonly Regex Setext = new(@"^\s{0,3}(?:=+|-+)\s*$");
    private static readonly Regex PlainHeading = new(@"^(?:\d+(?:\.\d+)*\s+\p{Lu}[^.!?]{1,70}|[\p{Lu}][\p{Lu}\d &/–-]{3,64})$");
    private static readonly Regex BadGlyph = new(@"[\uFFFD\u0000\u25A1]|[\uE000-\uF8FF]");

    public static async Task<SourceDocument> OpenAsync(string name, Stream input, PdfReader? pdfReader,
        CancellationToken cancellationToken = default)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension is not (".pdf" or ".docx" or ".txt" or ".md" or ".markdown"))
            throw new InvalidDataException("Choose a PDF, DOCX, TXT, or Markdown file.");
        var data = await ReadBoundedAsync(input, MaxFileBytes, "The file exceeds 50 MB.", cancellationToken);
        var title = Path.GetFileNameWithoutExtension(name);
        if (extension == ".pdf")
        {
            if (pdfReader is null)
                throw new InvalidDataException("PDF extraction is unavailable on this device.");
            return FromPdf(title, await pdfReader(data, cancellationToken));
        }
        if (extension == ".docx")
            return FromDocx(title, data);

        try
        {
            using var reader = new StreamReader(new MemoryStream(data), new UTF8Encoding(false, true), true);
            return FromText(await reader.ReadToEndAsync(cancellationToken), title, extension != ".txt");
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return FromText(Encoding.GetEncoding(1252).GetString(data), title, extension != ".txt");
        }
    }

    public static SourceDocument FromText(string text, string title = "Pasted text", bool markdown = true)
    {
        CheckLength(text.Length);
        var source = new SourceBuilder(title);
        var paragraph = new List<string>();
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        char? fence = null;
        var firstHeading = true;
        var inTable = false;

        void Flush()
        {
            source.Add(string.Join(" ", paragraph));
            paragraph.Clear();
        }

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            var next = index + 1 < lines.Length ? lines[index + 1] : "";
            if (markdown && (line.StartsWith(new string((char)96, 3)) || line.StartsWith("~~~")) &&
                (fence is null || line[0] == fence))
            {
                Flush();
                fence = fence is null ? line[0] : null;
                continue;
            }
            if (line.Length == 0)
            {
                Flush();
                inTable = false;
                continue;
            }

            var kind = BlockKind.Paragraph;
            var isTitle = false;
            if (fence is null)
            {
                if (markdown && Atx.Match(line) is { Success: true } heading)
                {
                    isTitle = firstHeading && line.StartsWith("# ");
                    line = heading.Groups[1].Value;
                    kind = BlockKind.Heading;
                }
                else if (markdown && !line.Contains('|') && !ListLine.IsMatch(line) && Setext.IsMatch(next))
                {
                    isTitle = firstHeading && next.TrimStart().StartsWith('=');
                    kind = BlockKind.Heading;
                    index++;
                }
                else if (markdown && TableRule.IsMatch(line))
                {
                    inTable = true;
                    continue;
                }
                else if (markdown && (inTable && line.Contains('|') ||
                    line.Count(character => character == '|') >= 2 || TableRule.IsMatch(next)))
                {
                    line = string.Join(" | ", line.Trim('|').Split('|').Select(cell => cell.Trim()));
                    kind = BlockKind.TableRow;
                }
                else if (ListLine.IsMatch(line))
                    kind = BlockKind.ListItem;
                else if ((index == 0 || string.IsNullOrWhiteSpace(lines[index - 1])) &&
                         index + 1 < lines.Length && PlainHeading.IsMatch(line))
                {
                    kind = BlockKind.Heading;
                    isTitle = firstHeading && index == 0;
                }
            }
            if (kind == BlockKind.Paragraph)
            {
                inTable = false;
                paragraph.Add(line);
            }
            else
            {
                Flush();
                source.Add(line, kind, isTitle: isTitle);
                if (kind == BlockKind.Heading)
                    firstHeading = false;
            }
        }
        Flush();
        return RequireText(source.Build());
    }

    private static SourceDocument FromDocx(string title, byte[] data)
    {
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        var body = ReadXml(zip, "word/document.xml")?.Root?.Element(Word + "body")
            ?? throw new InvalidDataException("The DOCX main body is missing.");
        var metadata = ReadXml(zip, "docProps/core.xml")?.Descendants(
            XName.Get("title", "http://purl.org/dc/elements/1.1/")).FirstOrDefault()?.Value;
        var styles = ReadXml(zip, "word/styles.xml")?.Descendants(Word + "style")
            .Where(style => style.Attribute(Word + "styleId") is not null)
            .GroupBy(style => style.Attribute(Word + "styleId")!.Value, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var source = new SourceBuilder(string.IsNullOrWhiteSpace(metadata) ? title : metadata.Trim());
        foreach (var element in body.Elements())
        {
            if (element.Name == Word + "p")
            {
                var properties = element.Element(Word + "pPr");
                var style = properties?.Element(Word + "pStyle")?.Attribute(Word + "val")?.Value ?? "";
                var declaration = styles?.GetValueOrDefault(style);
                var name = declaration?.Element(Word + "name")?.Attribute(Word + "val")?.Value ?? style;
                var isTitle = name.Equals("Title", StringComparison.OrdinalIgnoreCase);
                var isHeading = isTitle || name.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) ||
                    HasOutline(properties) || HasOutline(declaration?.Element(Word + "pPr"));
                var isList = properties?.Element(Word + "numPr") is not null ||
                    name.StartsWith("List", StringComparison.OrdinalIgnoreCase);
                source.Add(WordText(element), isHeading ? BlockKind.Heading : isList ? BlockKind.ListItem : BlockKind.Paragraph,
                    isTitle: isTitle);
            }
            if (element.Name == Word + "tbl")
                foreach (var row in element.Elements(Word + "tr"))
                    source.Add(string.Join(" | ", row.Elements(Word + "tc").Select(cell =>
                        string.Join(" / ", cell.Descendants(Word + "p").Select(WordText)))), BlockKind.TableRow);
        }
        return RequireText(source.Build());
    }

    private static bool HasOutline(XElement? properties) =>
        int.TryParse(properties?.Element(Word + "outlineLvl")?.Attribute(Word + "val")?.Value, out var level)
        && level is >= 0 and <= 8;

    private static string WordText(XElement paragraph) => string.Concat(paragraph.Descendants()
        .Where(element => element.Name.Namespace == Word && !element.Ancestors(Word + "del").Any())
        .Select(element => element.Name.LocalName switch
        {
            "t" => element.Value, "tab" or "br" or "cr" => " ", _ => ""
        }));

    private static XDocument? ReadXml(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path);
        if (entry is null)
            return null;
        if (entry.Length > 20_000_000)
            throw new InvalidDataException("A DOCX component exceeds the extraction limit.");
        using var input = entry.Open();
        using var xml = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 20_000_000
        });
        return XDocument.Load(xml);
    }

    private static SourceDocument FromPdf(string fallbackTitle, PdfText pdf)
    {
        CheckLength(pdf.Pages.Sum(page => (long)page.Length));
        var source = new SourceBuilder(string.IsNullOrWhiteSpace(pdf.Title) ? fallbackTitle : pdf.Title.Trim());
        var suspect = new SortedSet<int>(pdf.SuspectPages ?? []);
        var blank = new List<int>();
        for (var index = 0; index < pdf.Pages.Count; index++)
        {
            var page = index + 1;
            var text = pdf.Pages[index];
            if (string.IsNullOrWhiteSpace(text))
            {
                blank.Add(page);
                continue;
            }
            if (BadGlyph.IsMatch(text))
                suspect.Add(page);
            var paragraph = new List<string>();
            void Flush()
            {
                source.Add(string.Join(" ", paragraph), page: page);
                paragraph.Clear();
            }
            foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
            {
                var line = raw.Trim();
                var kind = PlainHeading.IsMatch(line) ? BlockKind.Heading
                    : ListLine.IsMatch(line) ? BlockKind.ListItem
                    : Regex.IsMatch(line, @"\S {3,}\S") ? BlockKind.TableRow : BlockKind.Paragraph;
                if (line.Length == 0 || kind != BlockKind.Paragraph)
                {
                    Flush();
                    if (kind == BlockKind.TableRow)
                        line = Regex.Replace(line, @" {3,}", " | ");
                    source.Add(line, kind, page,
                        isTitle: page == 1 && kind == BlockKind.Heading && string.IsNullOrWhiteSpace(pdf.Title));
                }
                else
                    paragraph.Add(line);
            }
            Flush();
        }
        if (blank.Count == pdf.Pages.Count)
            throw new InvalidDataException("This PDF has no extractable text. It may be scanned or image-only.");
        var warnings = new List<string>();
        if (blank.Count > 0)
            warnings.Add($"PDF pages with no extractable text: {DescribePages(blank)}.");
        if (suspect.Count > 0)
            warnings.Add($"Some characters may be unclear on PDF pages {DescribePages(suspect)}. Check figures against the original.");
        return RequireText(source.Build(warnings: warnings.ToArray()));
    }

    private static string DescribePages(IEnumerable<int> pages) =>
        string.Join(", ", pages.Take(16)) + (pages.Skip(16).Any() ? ", …" : "");

    private static void CheckLength(long length)
    {
        if (length > MaxTextLength)
            throw new InvalidDataException("The extracted text exceeds 5 million characters.");
    }

    internal static SourceDocument RequireText(SourceDocument source)
    {
        if (source.Blocks.Length == 0 || source.WordCount == 0)
            throw new InvalidDataException("There is no readable text in this source.");
        CheckLength(source.Blocks.Sum(block => (long)block.Text.Length));
        return source;
    }

    internal static async Task<byte[]> ReadBoundedAsync(Stream stream, int limit, string message,
        CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken)) != 0)
        {
            if (output.Length + count > limit)
                throw new InvalidDataException(message);
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }
}
