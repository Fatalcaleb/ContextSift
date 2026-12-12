using ContextSift.Core;

namespace ContextSift.Mobile;

internal sealed class Workflow(string cacheDirectory, PdfReader pdfReader)
{
    private readonly PageCache cache = new(cacheDirectory);
    public SourceDocument? Source { get; private set; }
    public Brief? Brief { get; private set; }

    public void Reset()
    {
        Source = null;
        Brief = null;
    }

    public async Task ImportAsync(string name, Stream stream) =>
        SetSource(await Task.Run(() => DocumentImport.OpenAsync(name, stream, pdfReader)));

    public async Task FetchAsync(string url)
    {
        using var import = new WebImport();
        var source = await Task.Run(() => import.FetchAsync(url));
        await cache.SaveAsync(source);
        SetSource(source);
    }

    public Task<IReadOnlyList<SavedPage>> SavedAsync() => cache.ListAsync();

    public async Task OpenSavedAsync(SavedPage page) => SetSource(await cache.OpenAsync(page.Path));

    public async Task<Brief> GenerateAsync(string paste, string focus, int size, string custom)
    {
        var limit = size switch
        {
            0 => BriefBuilder.Short,
            2 => BriefBuilder.Detailed,
            3 when int.TryParse(custom, out var value) => value,
            3 => 0,
            _ => BriefBuilder.Standard
        };
        if (limit is < 1 or > BriefBuilder.MaximumLimit)
            throw new InvalidDataException("Enter a word limit from 1 to 10,000.");
        var source = Source;
        if (source is null && string.IsNullOrWhiteSpace(paste))
            throw new InvalidDataException("Choose a file, paste text, or import a public web page.");
        return Brief = await Task.Run(() => BriefBuilder.Generate(source ?? DocumentImport.FromText(paste), focus, limit));
    }

    private void SetSource(SourceDocument source)
    {
        Source = source;
        Brief = null;
    }

    public string Context(Excerpt excerpt)
    {
        var blocks = Brief!.Source.Blocks;
        var index = excerpt.Block.Id - 1;
        var start = Math.Max(0, index - 1);
        var end = Math.Min(blocks.Length, index + (excerpt.IncludesNextBlock ? 3 : 2));
        return "Selected excerpt\n" + excerpt.Text + "\n\nSurrounding source\n" +
            string.Join("\n\n", blocks[start..end].Select(block => $"[{block.Reference}]\n{block.Text}"));
    }
}
