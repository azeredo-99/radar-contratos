using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Radar.Ingestion.Parsing;

/// <summary>
/// Reads the single JSON array inside a yearly ZIP as a stream, one contract at a time.
/// The 2026 file is about 700 MB uncompressed, so it is never loaded whole.
/// </summary>
public static class ContractFileReader
{
    public static async IAsyncEnumerable<JsonElement> ReadAsync(
        string zipPath, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var zip = await ZipFile.OpenReadAsync(zipPath, cancellationToken);
        var entries = zip.Entries.Where(e => e.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).ToList();
        if (entries.Count != 1)
        {
            throw new InvalidDataException($"Expected one JSON file in {Path.GetFileName(zipPath)}, found {entries.Count}.");
        }

        await using var stream = await entries[0].OpenAsync(cancellationToken);
        await foreach (var element in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(stream, cancellationToken: cancellationToken))
        {
            yield return element;
        }
    }
}
