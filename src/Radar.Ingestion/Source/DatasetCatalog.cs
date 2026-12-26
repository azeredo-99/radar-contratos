using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Radar.Ingestion.Source;

/// <summary>One yearly ZIP as listed by the dados.gov.pt dataset API.</summary>
public sealed record SourceFile(
    int Year,
    string ResourceId,
    Uri Url,
    string Sha1,
    long? SizeBytes,
    DateTimeOffset? ModifiedAt);

/// <summary>Lists the yearly ZIP files of the Portal BASE dataset, with their SHA-1 checksums.</summary>
public sealed partial class DatasetCatalog(HttpClient http)
{
    /// <summary>
    /// The dataset id, which stays the same if the publisher renames the dataset
    /// (its slug currently ends in «2012-a-2026»).
    /// </summary>
    public static readonly Uri DefaultDatasetUrl = new("https://dados.gov.pt/api/1/datasets/66d72d488ca4b7cb2de28712/");

    public async Task<IReadOnlyList<SourceFile>> GetYearFilesAsync(Uri datasetUrl, CancellationToken cancellationToken)
    {
        await using var stream = await http.GetStreamAsync(datasetUrl, cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return Parse(document.RootElement);
    }

    internal static IReadOnlyList<SourceFile> Parse(JsonElement dataset)
    {
        var files = new Dictionary<int, SourceFile>();
        foreach (var resource in dataset.GetProperty("resources").EnumerateArray())
        {
            var match = YearZip().Match(resource.GetProperty("title").GetString() ?? "");
            if (!match.Success)
            {
                continue;
            }

            if (!resource.TryGetProperty("checksum", out var checksum)
                || checksum.ValueKind != JsonValueKind.Object
                || checksum.GetProperty("type").GetString() != "sha1")
            {
                throw new InvalidDataException($"Resource {match.Value} has no SHA-1 checksum.");
            }

            var year = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var file = new SourceFile(
                year,
                resource.GetProperty("id").GetString()!,
                new Uri(resource.GetProperty("latest").GetString()!),
                checksum.GetProperty("value").GetString()!.ToLowerInvariant(),
                resource.TryGetProperty("filesize", out var size) && size.ValueKind == JsonValueKind.Number ? size.GetInt64() : null,
                resource.TryGetProperty("last_modified", out var modified) && modified.ValueKind == JsonValueKind.String
                    ? DateTimeOffset.Parse(modified.GetString()!, CultureInfo.InvariantCulture)
                    : null);

            if (!files.TryAdd(year, file))
            {
                throw new InvalidDataException($"The dataset lists two ZIP files for {year}.");
            }
        }

        return [.. files.Values.OrderBy(f => f.Year)];
    }

    [GeneratedRegex(@"^contratos(\d{4})\.zip$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex YearZip();
}
