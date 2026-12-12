using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ContextSift.Core;

public sealed record SavedPage(string Path, string Title, string Url);

public sealed class PageCache(string directory)
{
    public async Task SaveAsync(SourceDocument source, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(source.Url);
        Directory.CreateDirectory(directory);
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.Url)));
        var path = Path.Combine(directory, name + ".json");
        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var stream = File.Create(temporary))
                await JsonSerializer.SerializeAsync(stream, source, CacheJson.Default.SourceDocument, cancellationToken);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public async Task<IReadOnlyList<SavedPage>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(directory))
            return [];
        var entries = new List<SavedPage>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
        {
            try
            {
                var source = await OpenAsync(path, cancellationToken);
                if (source.Url is { } url)
                    entries.Add(new(path, source.Title, url));
            }
            catch (Exception error) when (error is InvalidDataException or IOException or JsonException)
            {
                // A stale or partially copied cache entry should not hide other saved pages.
            }
        }
        return entries.OrderBy(entry => entry.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Url, StringComparer.Ordinal).ToArray();
    }

    public async Task<SourceDocument> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        if (!string.Equals(Path.GetDirectoryName(fullPath), Path.GetFullPath(directory), StringComparison.Ordinal) ||
            Path.GetExtension(fullPath) != ".json")
            throw new InvalidDataException("Choose a page from the saved pages list.");
        await using var stream = File.OpenRead(fullPath);
        return await JsonSerializer.DeserializeAsync(stream, CacheJson.Default.SourceDocument, cancellationToken)
            ?? throw new InvalidDataException("The saved page is empty.");
    }
}

[JsonSerializable(typeof(SourceDocument))]
internal sealed partial class CacheJson : JsonSerializerContext;
