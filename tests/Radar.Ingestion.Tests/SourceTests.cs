using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Radar.Ingestion.Parsing;
using Radar.Ingestion.Source;
using Radar.Ingestion.Tests.Support;

namespace Radar.Ingestion.Tests;

public sealed class SourceTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "radar-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Trimmed copy of the dataset API response: one ZIP and one XLSX per year, plus noise.
    private const string Catalog = """
        {
          "id": "66d72d488ca4b7cb2de28712",
          "resources": [
            { "id": "dc5d0543", "title": "contratos2026.zip", "format": "zip",
              "checksum": { "type": "sha1", "value": "2AB9FFD248D74B71D72310CEC0597E72BC4AE543" },
              "latest": "https://dados.gov.pt/api/1/datasets/r/dc5d0543", "filesize": 76490311,
              "last_modified": "2026-12-20T10:58:41.511000+00:00" },
            { "id": "344d19b2", "title": "contratos2026.xlsx", "format": "xlsx",
              "checksum": { "type": "sha1", "value": "034e3c6262e788663441f5ef96bc80d8dcd4d21d" },
              "latest": "https://dados.gov.pt/api/1/datasets/r/344d19b2" },
            { "id": "7d993ea1", "title": "contratos2012.zip", "format": "zip",
              "checksum": { "type": "sha1", "value": "0a4839e46cd5d53444cf0ed9af4b327f0de75b4f" },
              "latest": "https://dados.gov.pt/api/1/datasets/r/7d993ea1", "filesize": 16006340,
              "last_modified": "2026-12-20T11:00:33.574000+00:00" },
            { "id": "aaaa", "title": "Dicionário de dados.pdf", "format": "pdf",
              "latest": "https://dados.gov.pt/api/1/datasets/r/aaaa" }
          ]
        }
        """;

    [Fact]
    public void Lists_only_the_yearly_zip_files_in_year_order()
    {
        var files = DatasetCatalog.Parse(JsonDocument.Parse(Catalog).RootElement);

        Assert.Equal([2012, 2026], files.Select(f => f.Year));
        var current = files[1];
        Assert.Equal("dc5d0543", current.ResourceId);
        Assert.Equal(new Uri("https://dados.gov.pt/api/1/datasets/r/dc5d0543"), current.Url);
        Assert.Equal("2ab9ffd248d74b71d72310cec0597e72bc4ae543", current.Sha1);
        Assert.Equal(76490311, current.SizeBytes);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 10, 58, 41, 511, TimeSpan.Zero), current.ModifiedAt);
    }

    [Fact]
    public void A_zip_without_a_checksum_is_an_error()
    {
        var json = Catalog.Replace("""
            "checksum": { "type": "sha1", "value": "0a4839e46cd5d53444cf0ed9af4b327f0de75b4f" },
            """, "");

        Assert.Throws<InvalidDataException>(() => DatasetCatalog.Parse(JsonDocument.Parse(json).RootElement));
    }

    [Fact]
    public async Task Reads_the_catalog_over_http()
    {
        using var http = new HttpClient(new StubHandler(_ => Ok(Encoding.UTF8.GetBytes(Catalog))));

        var files = await new DatasetCatalog(http).GetYearFilesAsync(DatasetCatalog.DefaultDatasetUrl, CancellationToken.None);

        Assert.Equal(2, files.Count);
    }

    [Fact]
    public async Task Downloads_and_verifies_a_file()
    {
        var bytes = Encoding.UTF8.GetBytes("zip bytes");
        var handler = new StubHandler(_ => Ok(bytes));
        using var http = new HttpClient(handler);

        var path = await new FileDownloader(http).DownloadAsync(File(Sha1(bytes)), directory, CancellationToken.None);

        Assert.Equal(bytes, await System.IO.File.ReadAllBytesAsync(path));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Reuses_a_verified_copy_instead_of_downloading_again()
    {
        var bytes = Encoding.UTF8.GetBytes("zip bytes");
        var handler = new StubHandler(_ => Ok(bytes));
        using var http = new HttpClient(handler);
        var downloader = new FileDownloader(http);

        await downloader.DownloadAsync(File(Sha1(bytes)), directory, CancellationToken.None);
        await downloader.DownloadAsync(File(Sha1(bytes)), directory, CancellationToken.None);

        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task A_checksum_mismatch_fails_and_leaves_no_file()
    {
        using var http = new HttpClient(new StubHandler(_ => Ok(Encoding.UTF8.GetBytes("truncated"))));

        await Assert.ThrowsAsync<ChecksumMismatchException>(() =>
            new FileDownloader(http).DownloadAsync(File(new string('0', 40)), directory, CancellationToken.None));

        Assert.Empty(Directory.GetFiles(directory));
    }

    [Fact]
    public async Task Streams_the_contracts_of_a_yearly_zip()
    {
        var path = SampleContracts.Zip(directory, 2026, SampleContracts.Contract(1), SampleContracts.Contract(2), SampleContracts.Contract(3));

        var ids = new List<long>();
        await foreach (var element in ContractFileReader.ReadAsync(path))
        {
            ids.Add(ContractParser.Parse(element).Contract!.Id);
        }

        Assert.Equal([1, 2, 3], ids);
    }

    [Fact]
    public async Task A_zip_must_hold_exactly_one_json_file()
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "contratos2026.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
        {
            zip.CreateEntry("a.json");
            zip.CreateEntry("b.json");
        }

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in ContractFileReader.ReadAsync(path))
            {
            }
        });
    }

    private static SourceFile File(string sha1) =>
        new(2026, "dc5d0543", new Uri("https://dados.gov.pt/api/1/datasets/r/dc5d0543"), sha1, null, null);

    private static string Sha1(byte[] bytes) => Convert.ToHexStringLower(SHA1.HashData(bytes));

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(respond(request));
        }
    }
}
