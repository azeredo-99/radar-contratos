using System.Globalization;
using Npgsql;
using Radar.Alerts;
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
//   Radar.Worker alerts                send the alerts for the latest run that has not had them
//   Radar.Worker ingest [--year 2026]... [--force] [--file contratos2026.zip]...
//                                      run once and exit (exit code 1 if any year failed)
var command = args is ["migrate" or "ingest" or "entities" or "index" or "reindex" or "alerts" or "signals", ..] ? args[0] : null;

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
builder.Services.AddTransient<ContractSearch>();

// Alerts are sent when they have a signing key (the same key as the API's).
var alerts = builder.Configuration.GetSection("Alerts").Get<AlertOptions>();
if (alerts is { SigningKey.Length: > 0 })
{
    alerts.Validate();
    builder.Services.AddSingleton(alerts);
    builder.Services.AddSingleton<AlertTokens>();
    builder.Services.AddSingleton<AlertEmails>();
    builder.Services.AddSingleton<AlertStore>();
    builder.Services.AddSingleton<IAlertMailer, SmtpAlertMailer>();
    builder.Services.AddTransient<AlertSender>();
}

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
    case "signals":
        // Recomputes the signals of the latest loaded run. The index already covers that run, so
        // the changed contracts reach it with a rebuild.
        var signalClock = System.Diagnostics.Stopwatch.StartNew();
        var dataSource = host.Services.GetRequiredService<NpgsqlDataSource>();
        long latestRun;
        await using (var latest = dataSource.CreateCommand("SELECT coalesce(max(id), 0) FROM ingestion_runs WHERE status IN ('succeeded', 'partial')"))
        {
            latestRun = (long)(await latest.ExecuteScalarAsync(cancel.Token))!;
        }

        var signals = await new SignalBuilder(dataSource).RebuildAsync(latestRun, cancel.Token);
        Console.WriteLine($"{signals.DirectAwardAfterLimit} direct awards after the cumulative limit, {signals.SingleBid} tenders with one bid, {signals.ContractsChanged} contracts changed, in {signalClock.Elapsed.TotalSeconds:F1} s. Run reindex to update the search index.");
        return 0;
    case "index" or "reindex":
        var indexer = host.Services.GetRequiredService<ContractIndexer>();
        var indexed = command == "index" ? await indexer.IndexChangesAsync(cancel.Token) : await indexer.RebuildAsync(cancel.Token);
        Console.WriteLine($"{indexed.Mode}: {indexed.Indexed} indexed, {indexed.Deleted} deleted, {indexed.DocumentCount} in {indexed.IndexName}, in {indexed.Duration.TotalSeconds:F0} s, peak memory {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MB");
        return 0;
    case "alerts":
        if (host.Services.GetService<AlertSender>() is not { } alertSender)
        {
            Console.Error.WriteLine("Alerts are off: set Alerts:SigningKey.");
            return 1;
        }

        // The latest run that was indexed: its contracts are the ones searches can find.
        long indexedRun;
        await using (var latest = host.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand(
            "SELECT coalesce(max(r.id), 0) FROM ingestion_runs r, search_index_state s WHERE r.status IN ('succeeded', 'partial') AND r.id <= s.indexed_run_id"))
        {
            indexedRun = (long)(await latest.ExecuteScalarAsync(cancel.Token))!;
        }

        var result = await alertSender.SendForRunAsync(indexedRun, cancel.Token);
        Console.WriteLine($"Run {indexedRun}: {result.Alerts} alerts due, {result.Sent} sent, {result.NothingNew} with nothing new, {result.Failed} failed, {result.Skipped} already handled");
        return result.Failed == 0 ? 0 : 1;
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
            if (summary.RunId is { } runId && host.Services.GetService<AlertSender>() is { } sender)
            {
                var sent = await sender.SendForRunAsync(runId, cancel.Token);
                Console.WriteLine($"alerts: {sent.Sent} sent, {sent.NothingNew} with nothing new, {sent.Failed} failed");
            }
        }

        foreach (var year in summary.Years)
        {
            Console.WriteLine(year.Result is { } r
                ? $"{year.Year}: {year.Status}, {r.ReadCount} read, {r.Inserted} new, {r.Updated} changed, {r.Unchanged} unchanged ({r.Reparsed} re-read), {r.Missing} missing, {r.Rejected} rejected, {r.FieldChanges} field changes"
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
