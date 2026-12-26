using System.Globalization;
using Npgsql;
using Radar.Ingestion;
using Radar.Ingestion.Source;
using Radar.Ingestion.Storage;
using Radar.Search;
using Radar.Worker;

// Usage:
//   Radar.Worker                       run the weekly schedule
//   Radar.Worker migrate               apply database migrations and exit
//   Radar.Worker entities              rebuild entities from the loaded contracts and exit
//   Radar.Worker index                 send contracts changed since the last indexing to Elasticsearch
//   Radar.Worker reindex               build a new search index from every contract and switch to it
//   Radar.Worker ingest [--year 2026]... [--force] [--file contratos2026.zip]...
//                                      run once and exit (exit code 1 if any year failed)
var command = args is ["migrate" or "ingest" or "entities" or "index" or "reindex", ..] ? args[0] : null;

// Command options are read below, so they are not passed on as configuration.
var builder = Host.CreateApplicationBuilder(command is null ? args : []);

var connectionString = builder.Configuration.GetConnectionString("Radar")
    ?? throw new InvalidOperationException("Set ConnectionStrings:Radar (for example ConnectionStrings__Radar).");
builder.Services.AddSingleton(NpgsqlDataSource.Create(connectionString));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(builder.Configuration.GetSection("Ingestion").Get<IngestionOptions>() ?? new IngestionOptions());
builder.Services.AddSingleton(builder.Configuration.GetSection("Schedule").Get<WeeklySchedule>() ?? new WeeklySchedule());
builder.Services.AddSingleton<SchemaMigrator>();
builder.Services.AddHttpClient<DatasetCatalog>(Configure);
builder.Services.AddHttpClient<FileDownloader>(http =>
{
    Configure(http);
    http.Timeout = TimeSpan.FromMinutes(15);
});
builder.Services.AddTransient<IngestionRunner>();

var search = builder.Configuration.GetSection("Search").Get<SearchOptions>() ?? new SearchOptions();
builder.Services.AddSingleton(search);
builder.Services.AddHttpClient<ElasticsearchClient>(http =>
{
    http.BaseAddress = search.ElasticsearchUrl;
    http.Timeout = TimeSpan.FromMinutes(5);
});
builder.Services.AddTransient<ContractIndexer>();

if (command is null)
{
    builder.Services.AddHostedService<WeeklyIngestionService>();
}

using var host = builder.Build();
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = command is not null; cancel.Cancel(); };

await host.Services.GetRequiredService<SchemaMigrator>().MigrateAsync(cancel.Token);

switch (command)
{
    case "migrate":
        return 0;
    case "entities":
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var built = await new EntityBuilder(host.Services.GetRequiredService<NpgsqlDataSource>()).RebuildAsync(cancel.Token);
        Console.WriteLine($"{built.Entities} entities ({built.NewEntities} new, {built.RemovedEntities} removed), {built.Names} spellings, {built.LinkedParties} parties linked, in {clock.Elapsed.TotalSeconds:F1} s");
        return 0;
    case "index" or "reindex":
        var indexer = host.Services.GetRequiredService<ContractIndexer>();
        var indexed = command == "index" ? await indexer.IndexChangesAsync(cancel.Token) : await indexer.RebuildAsync(cancel.Token);
        Console.WriteLine($"{indexed.Mode}: {indexed.Indexed} indexed, {indexed.Deleted} deleted, {indexed.DocumentCount} in {indexed.IndexName}, in {indexed.Duration.TotalSeconds:F0} s, peak memory {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MB");
        return 0;
    case "ingest":
        var request = new IngestionRequest
        {
            Trigger = "manual",
            Force = args.Contains("--force"),
            Years = Values(args, "--year").Select(y => int.Parse(y, CultureInfo.InvariantCulture)).ToHashSet(),
            LocalFiles = Values(args, "--file") is { Count: > 0 } paths
                ? [.. paths.Select(p => new LocalSourceFile(YearOf(p), p))]
                : null,
        };
        var summary = await host.Services.GetRequiredService<IngestionRunner>().RunAsync(request, cancel.Token);
        if (summary.Status is "succeeded" or "partial")
        {
            var changes = await host.Services.GetRequiredService<ContractIndexer>().IndexChangesAsync(cancel.Token);
            Console.WriteLine($"search: {changes.Mode}, {changes.Indexed} indexed, {changes.Deleted} deleted");
        }

        foreach (var year in summary.Years)
        {
            Console.WriteLine(year.Result is { } r
                ? $"{year.Year}: {year.Status}, {r.ReadCount} read, {r.Inserted} new, {r.Updated} changed, {r.Unchanged} unchanged, {r.Missing} missing, {r.Rejected} rejected, {r.FieldChanges} field changes"
                : $"{year.Year}: {year.Status}{(year.Error is null ? "" : $" ({year.Error})")}");
        }

        Console.WriteLine($"Run {summary.RunId}: {summary.Status}, peak memory {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MB");
        return summary.Status == "succeeded" ? 0 : 1;
    default:
        await host.RunAsync();
        return 0;
}

static void Configure(HttpClient http) =>
    http.DefaultRequestHeaders.UserAgent.ParseAdd("radar-contratos/0.1");

static List<string> Values(string[] args, string name) =>
    [.. args.Select((a, i) => (a, i)).Where(x => x.a == name && x.i + 1 < args.Length).Select(x => args[x.i + 1])];

static int YearOf(string path) =>
    System.Text.RegularExpressions.Regex.Match(Path.GetFileName(path), @"(20\d{2})") is { Success: true } m
        ? int.Parse(m.Value, CultureInfo.InvariantCulture)
        : throw new ArgumentException($"Cannot tell the year from the file name {path}.");
