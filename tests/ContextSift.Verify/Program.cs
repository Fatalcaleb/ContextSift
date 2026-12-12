using System.IO.Compression;
using System.Net;
using System.Text;
using ContextSift.Core;

var folder = Path.GetFullPath(args.FirstOrDefault(arg => arg != "--live") ?? "artifacts/verification");
Directory.CreateDirectory(folder);

const string rule = "The ventilation system must not run unless the filter is installed.";
const string html = """
<!doctype html><html><head><title>Shop web guide</title></head><body>
<nav>MENU SECRET</nav><main><article><h1>Shop web guide</h1>
<div class="advertisement">ADVERTISEMENT SECRET</div><h2>Installation</h2>
<p>The ventilation system must not run unless the filter is installed.</p>
<ul><li>Check the seal.</li><li>Record the model.</li></ul>
<table><tr><th>Clearance</th><td>12 cm</td></tr></table>
<p>The checklist is due 2040-08-19.</p></article></main><footer>FOOTER SECRET</footer>
</body></html>
""";
await File.WriteAllTextAsync(Path.Combine(folder, "policy.txt"), $"SHOP POLICY\n\nINSTALLATION\n\n{rule}\n\nSave the test results.");
await File.WriteAllTextAsync(Path.Combine(folder, "policy.md"), $"# Shop policy\n\n## Installation\n\n{rule}\n\nItem | Value\n--- | ---\nClearance | 12 cm");
await File.WriteAllTextAsync(Path.Combine(folder, "long.txt"),
    string.Join("\n\n", Enumerable.Range(1, 9000).Select(number =>
        $"Routine note {number}: inspect the cart throughout the day, record routine activity, and confirm the dock is clean.")) +
    "\n\nThe terminal deadline is 2040-08-19. Do not discard these records.");
using (var docx = ZipFile.Open(Path.Combine(folder, "policy.docx"), ZipArchiveMode.Update))
{
    docx.GetEntry("word/document.xml")?.Delete();
    using var xml = new StreamWriter(docx.CreateEntry("word/document.xml").Open());
    xml.Write($"""
        <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
        <w:p><w:pPr><w:pStyle w:val="Title"/></w:pPr><w:r><w:t>Shop policy</w:t></w:r></w:p>
        <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>Installation</w:t></w:r></w:p>
        <w:p><w:r><w:t>{rule}</w:t></w:r></w:p>
        <w:tbl><w:tr><w:tc><w:p><w:r><w:t>Clearance</w:t></w:r></w:p></w:tc>
        <w:tc><w:p><w:r><w:t>12 cm</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
        </w:body></w:document>
        """);
}
await File.WriteAllBytesAsync(Path.Combine(folder, "policy.pdf"), BuildPdf("SHOP POLICY", $"INSTALLATION|{rule}"));
await File.WriteAllBytesAsync(Path.Combine(folder, "scanned.pdf"), BuildPdf("", ""));
await File.WriteAllBytesAsync(Path.Combine(folder, "mixed.pdf"), BuildPdf("", $"INSTALLATION|{rule}"));

if (args.Contains("--live"))
{
    using var live = new WebImport();
    try
    {
        var imported = await live.FetchAsync("https://example.com/");
        Console.WriteLine($"Live import passed: {imported.Title} ({imported.WordCount} words)");
    }
    catch (InvalidDataException error)
    {
        Console.Error.WriteLine($"Live import could not complete: {error.Message} {error.InnerException?.Message}");
        Environment.ExitCode = 2;
    }
    return;
}

await using (var input = File.OpenRead(Path.Combine(folder, "policy.docx")))
{
    var source = await DocumentImport.OpenAsync("policy.docx", input, null);
    Check(source.Title == "Shop policy" && source.Blocks.Any(block => block.Kind == BlockKind.TableRow &&
        block.Text == "Clearance | 12 cm"), "DOCX title, heading and table");
}
await using (var input = File.OpenRead(Path.Combine(folder, "policy.md")))
{
    var source = await DocumentImport.OpenAsync("policy.md", input, null);
    Check(source.Blocks.Count(block => block.Kind == BlockKind.TableRow) == 2, "Markdown table with two columns");
}
var policy = DocumentImport.FromText($"# Shop policy\n\n## Installation\n\n{rule}\n\n" +
    "The test can proceed on the bench. However, it must not proceed outside the test enclosure.\n\n" +
    "## Deadlines\n\nThe deposit is due 2040-08-19. The maximum deposit is 12.5 USD.\n\n## Appendix\n\nRecord the final reading.");
var focused = BriefBuilder.Generate(policy, "ventilation system, nonexistent phrase", 120);
Check(focused.Excerpts.Count() == 1 && focused.Excerpts[0].Text == rule, "focus preserves exact wording and exceptions");
Check(focused.Messages.Any(message => message.Contains("nonexistent phrase")), "missing focus feedback");
Check(focused.Format() == BriefBuilder.Generate(policy, "ventilation system, nonexistent phrase", 120).Format(), "deterministic output");
Check(BriefBuilder.Generate(policy, "nevermatched", 120).Excerpts.Length > 0, "general fallback when every focus term is missing");
var shortBrief = BriefBuilder.Generate(policy, "ventilation system", 10);
Check(shortBrief.Excerpts.Length == 0 && shortBrief.CondensedWords <= 10 &&
    shortBrief.Messages.Any(message => message.Contains("left out")), "complete excerpts and limit feedback");
Check(BriefBuilder.Generate(policy, "", 120).Excerpts.Select(excerpt => excerpt.Block.Section).Distinct().Count() == 3,
    "major section coverage");
var continuation = DocumentImport.FromText("Equipment must be shut down before cleaning.\n\nHowever, this requirement does not apply to the inspection mode.");
Check(BriefBuilder.Generate(continuation, "shut down", 100).Excerpts.Single().Text.Contains("does not apply"),
    "keeps exception in following paragraph");

await using (var input = File.OpenRead(Path.Combine(folder, "long.txt")))
{
    var source = await DocumentImport.OpenAsync("long.txt", input, null);
    var brief = BriefBuilder.Generate(source, "terminal deadline", 120);
    Check(source.WordCount > 100_000 && brief.Excerpts.Single().Text.Contains("2040-08-19"), "long document focus scans all blocks");
}
var importedPage = WebImport.Extract(html, "https://example.com/guide");
Check(importedPage.Title == "Shop web guide" &&
    importedPage.Blocks.All(block => !block.Text.Contains("SECRET")) &&
    importedPage.Blocks.Any(block => block.Text == "Clearance | 12 cm"), "HTML article, headings, list and table extraction");
var cache = new PageCache(Path.Combine(folder, "pages"));
await cache.SaveAsync(importedPage);
var entry = (await cache.ListAsync()).Single();
var fromDisk = await cache.OpenAsync(entry.Path);
Check(BriefBuilder.Generate(fromDisk, "ventilation", 120).Format() ==
    BriefBuilder.Generate(importedPage, "ventilation", 120).Format(), "saved HTML source reopened and summarized offline");

foreach (var address in new[] { "127.0.0.1", "10.40.7.1", "172.31.4.1", "192.168.1.1", "169.254.169.254",
    "100.100.100.100", "::1", "::ffff:127.0.0.1", "fe80::1", "fc00::1", "64:ff9b::a00:1", "2002:7f00:1::1" })
    Check(!WebImport.IsPublic(IPAddress.Parse(address)), "blocked address " + address);
Check(WebImport.IsPublic(IPAddress.Parse("93.184.216.34")), "public address accepted");
await ThrowsAsync(async () =>
{
    using var reader = new WebImport(new Stub(_ => throw new InvalidOperationException("Private request reached network.")));
    await reader.FetchAsync("http://2130706433/");
}, "blocked", "alternate loopback spelling");
var attempts = 0;
await ThrowsAsync(async () =>
{
    using var reader = new WebImport(new Stub(_ =>
    {
        attempts++;
        var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
        redirect.Headers.Location = new Uri("http://[::ffff:7f00:1]/");
        return redirect;
    }));
    await reader.FetchAsync("http://example.com/");
}, "blocked", "redirect to mapped loopback");
Check(attempts == 1, "no private redirect request");
await ThrowsAsync(async () =>
{
    using var reader = new WebImport(new Stub(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));
    await reader.FetchAsync("https://example.com/");
}, "sign-in", "HTTP sign-in feedback");
using (var reader = new WebImport(new Stub(request =>
{
    if (request.RequestUri!.AbsolutePath == "/")
    {
        var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
        redirect.Headers.Location = new Uri("/article", UriKind.Relative);
        return redirect;
    }
    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html, Encoding.UTF8, "text/html") };
})))
{
    var page = await reader.FetchAsync("https://example.com/");
    Check(page.Url == "https://example.com/article" && page.Blocks.Any(block => block.Text == rule), "HTTP response and bounded redirect pipeline");
}
await ThrowsAsync(async () =>
{
    using var reader = new WebImport(new Stub(_ => new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(new string('a', 4 * 1024 * 1024 + 1), Encoding.UTF8, "text/html")
    }));
    await reader.FetchAsync("https://example.com/");
}, "4 MB", "download size limit");
Console.WriteLine("All core verification checks passed.");

static void Check(bool ok, string description)
{
    if (!ok)
        throw new InvalidOperationException(description);
    Console.WriteLine("PASS: " + description);
}

static async Task ThrowsAsync(Func<Task> action, string expected, string description)
{
    try
    {
        await action();
    }
    catch (InvalidDataException error) when (error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase))
    {
        Check(true, description);
        return;
    }
    Check(false, description);
}

static byte[] BuildPdf(string first, string second)
{
    static string Commands(string page) => page.Length == 0 ? "" : "BT /F1 12 Tf 70 730 Td (" +
        page.Replace("|", ") Tj 0 -25 Td (") + ") Tj ET";
    static string StreamObject(string commands) => $"<< /Length {commands.Length} >>\nstream\n{commands}\nendstream";

    var pages = new[] { Commands(first), Commands(second) };
    var objects = new[]
    {
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Resources << /Font << /F1 5 0 R >> >> /Contents 6 0 R >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Resources << /Font << /F1 5 0 R >> >> /Contents 7 0 R >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        StreamObject(pages[0]), StreamObject(pages[1])
    };
    var pdf = new StringBuilder("%PDF-1.4\n");
    var offsets = new List<int>();
    for (var index = 0; index < objects.Length; index++)
    {
        offsets.Add(pdf.Length);
        pdf.Append($"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
    }
    var start = pdf.Length;
    pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
    foreach (var offset in offsets)
        pdf.Append($"{offset:D10} 00000 n \n");
    pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
    return Encoding.ASCII.GetBytes(pdf.ToString());
}

internal sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
        Task.FromResult(respond(request));
}
