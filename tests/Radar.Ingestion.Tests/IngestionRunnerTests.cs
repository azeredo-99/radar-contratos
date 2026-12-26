using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Radar.Ingestion.Source;
using Radar.Ingestion.Tests.Support;
using static Radar.Ingestion.Tests.Support.SampleContracts;

namespace Radar.Ingestion.Tests;

[Collection(PostgresCollection.Name)]
public sealed class IngestionRunnerTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "radar-tests", Guid.NewGuid().ToString("N"));
    private NpgsqlDataSource db = null!;
    private IngestionRunner runner = null!;
    private HttpClient http = null!;

    public async Task InitializeAsync()
    {
        db = await postgres.NewDatabaseAsync();
        http = new HttpClient(new NoNetwork());
        runner = new IngestionRunner(
            db, new DatasetCatalog(http), new FileDownloader(http),
            new IngestionOptions { DownloadDirectory = directory }, NullLogger<IngestionRunner>.Instance);
    }

    public async Task DisposeAsync()
    {
        http.Dispose();
        await db.DisposeAsync();
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private Task<RunSummary> Run(bool force = false, params LocalSourceFile[] files) =>
        runner.RunAsync(new IngestionRequest { Trigger = "test", Force = force, LocalFiles = files }, CancellationToken.None);

    [Fact]
    public async Task Loads_each_year_and_logs_the_run()
    {
        var y2025 = new LocalSourceFile(2025, Zip(directory, 2025, Contract(1)));
        var y2026 = new LocalSourceFile(2026, Zip(directory, 2026, Contract(2), Contract(3)));

        var summary = await Run(false, y2026, y2025);

        Assert.Equal("succeeded", summary.Status);
        Assert.Equal([2025, 2026], summary.Years.Select(y => y.Year));
        Assert.Equal("succeeded", await Scalar<string>($"SELECT status FROM ingestion_runs WHERE id = {summary.RunId}"));
        Assert.True(await Scalar<bool>($"SELECT entities_duration_ms IS NOT NULL FROM ingestion_runs WHERE id = {summary.RunId}"));
        Assert.Equal(2, await Scalar<long>("SELECT count(*) FROM entities")); // the authority and the company
        Assert.Equal("2025:1,2026:2", await Scalar<string>("SELECT string_agg(year || ':' || contract_count, ',' ORDER BY year) FROM source_files"));
        Assert.Equal("2025:loaded:1,2026:loaded:2", await Scalar<string>(
            $"SELECT string_agg(year || ':' || status || ':' || inserted, ',' ORDER BY year) FROM ingestion_run_files WHERE run_id = {summary.RunId}"));
    }

    [Fact]
    public async Task A_year_whose_checksum_is_already_loaded_is_skipped()
    {
        var file = new LocalSourceFile(2026, Zip(directory, 2026, Contract(1)));
        await Run(false, file);

        var second = await Run(false, file);
        var forced = await Run(true, file);

        Assert.Equal("skipped", Assert.Single(second.Years).Status);
        Assert.True(await Scalar<bool>($"SELECT entities_duration_ms IS NULL FROM ingestion_runs WHERE id = {second.RunId}"));
        var reloaded = Assert.Single(forced.Years);
        Assert.Equal(("loaded", 1), (reloaded.Status, reloaded.Result!.Unchanged));
    }

    [Fact]
    public async Task A_broken_year_is_logged_and_the_others_still_load()
    {
        var broken = new LocalSourceFile(2025, ZipRaw(directory, 2025, "[{\"idcontrato\": \"1\""));
        var good = new LocalSourceFile(2026, Zip(directory, 2026, Contract(2)));

        var summary = await Run(false, broken, good);

        Assert.Equal("partial", summary.Status);
        Assert.Equal(["failed", "loaded"], summary.Years.Select(y => y.Status));
        Assert.Equal(1, await Scalar<long>("SELECT count(*) FROM contracts"));
        Assert.NotNull(await Scalar<string>($"SELECT error FROM ingestion_run_files WHERE run_id = {summary.RunId} AND year = 2025"));
        Assert.False(await Scalar<bool>("SELECT EXISTS (SELECT 1 FROM source_files WHERE year = 2025)"));
    }

    [Fact]
    public async Task Only_one_run_at_a_time()
    {
        await using var other = await db.OpenConnectionAsync();
        await using (var take = new NpgsqlCommand("SELECT pg_advisory_lock(7301202602)", other))
        {
            await take.ExecuteScalarAsync();
        }

        var summary = await Run(false, new LocalSourceFile(2026, Zip(directory, 2026, Contract(1))));

        Assert.Equal(IngestionRunner.AlreadyRunning, summary.Status);
        Assert.Null(summary.RunId);
    }

    private async Task<T> Scalar<T>(string sql)
    {
        await using var command = db.CreateCommand(sql);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Tests must not reach the network.");
    }
}
