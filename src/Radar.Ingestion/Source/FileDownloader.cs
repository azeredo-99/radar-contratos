using System.Security.Cryptography;

namespace Radar.Ingestion.Source;

public sealed class ChecksumMismatchException(string file, string expected, string actual)
    : Exception($"{file}: expected SHA-1 {expected}, got {actual}.");

/// <summary>Downloads a yearly ZIP and checks it against the SHA-1 published by the dataset API.</summary>
public sealed class FileDownloader(HttpClient http)
{
    /// <summary>
    /// Returns the path of a verified copy in <paramref name="directory"/>. A copy left by an
    /// earlier run with the same checksum is reused instead of downloaded again.
    /// </summary>
    public async Task<string> DownloadAsync(SourceFile file, string directory, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, $"contratos{file.Year}-{file.Sha1}.zip");
        if (File.Exists(target) && await Sha1Async(target, cancellationToken) == file.Sha1)
        {
            return target;
        }

        var partial = target + ".part";
        try
        {
            using var response = await http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var output = File.Create(partial))
            {
                await source.CopyToAsync(output, cancellationToken);
            }

            var actual = await Sha1Async(partial, cancellationToken);
            if (actual != file.Sha1)
            {
                throw new ChecksumMismatchException($"contratos{file.Year}.zip", file.Sha1, actual);
            }

            File.Move(partial, target, overwrite: true);
            return target;
        }
        finally
        {
            File.Delete(partial);
        }
    }

    public static async Task<string> Sha1Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA1.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexStringLower(hash);
    }
}
