using System.Text.RegularExpressions;

namespace ContextSift.Core;

public enum BlockKind { Heading, Paragraph, ListItem, TableRow }

public sealed record SourceBlock(int Id, int Section, string Heading, string Text, BlockKind Kind, int? Page)
{
    public string Reference => Page is int page ? $"Page {page}, block {Id}" : $"{Heading}, paragraph {Id}";
    public string ShortReference => Page is int page ? $"p. {page}, ¶{Id}" : $"¶{Id}";
}

public sealed record SourceDocument(string Title, SourceBlock[] Blocks, string[] Warnings, string? Url = null)
{
    public int WordCount => Blocks.Sum(block => TextRules.CountWords(block.Text));
}

internal sealed class SourceBuilder(string title)
{
    private readonly List<SourceBlock> blocks = [];
    private string heading = "Overview";
    private int section;
    private bool explicitTitle;

    public void Add(string value, BlockKind kind = BlockKind.Paragraph, int? page = null, bool isTitle = false)
    {
        value = TextRules.Space.Replace(value, " ").Trim();
        if (value.Length == 0)
            return;
        if (kind == BlockKind.Heading)
        {
            if (isTitle && !explicitTitle)
            {
                title = value;
                explicitTitle = true;
            }
            heading = value;
            section++;
        }
        blocks.Add(new(blocks.Count + 1, section, heading, value, kind, page));
    }

    public SourceDocument Build(string? url = null, params string[] warnings) =>
        new(title, blocks.ToArray(), warnings, url);
}

public static partial class TextRules
{
    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    internal static partial Regex SpacePattern();
    internal static Regex Space => SpacePattern();

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:[’'\-.,][\p{L}\p{N}]+)*", RegexOptions.CultureInvariant)]
    internal static partial Regex Words();

    public static int CountWords(string text) => Words().Count(text);
}
