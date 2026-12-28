using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Npgsql;
using Radar.Ingestion.Parsing;
using Radar.Ingestion.Source;
using Radar.Ingestion.Storage;

namespace Radar.Ingestion;

public sealed record IngestionRequest
{
    public required string Trigger { get; init; }

    /// <summary>Only these years. Empty means every year in the catalog.</summary>
    public IReadOnlySet<int> Years { get; init; } = new HashSet<int>();

    /// <summary>Load a file even if its checksum matches the version already loaded.</summary>
    public bool Force { get; init; }

    /// <summary>Use these files instead of the dataset API, for example ZIPs downloaded by hand.</summary>
    public IReadOnlyList<LocalSourceFile>? LocalFiles { get; init; }
}

public sealed record LocalSourceFile(int Year, string Path);

public sealed record YearOutcome(int Year, string Status, YearLoadResult? Result, string? Error);

public sealed record RunSummary(long? RunId, string Status, IReadOnlyList<YearOutcome> Years);

public sealed class IngestionOptions
{
    public Uri DatasetUrl { get; set; } = DatasetCatalog.DefaultDatasetUrl;

    /// <summary>Where downloaded ZIPs are kept. Each is named after its checksum and reused.</summary>
    public string DownloadDirectory { get; set; } = Path.Combine(Path.GetTempPath(), "radar-contratos");
}

/// <summary>
/// One ingestion run (ADR-0002): read the catalog, skip years whose checksum is already loaded,
/// download and load the rest. A year that fails is logged and the other years go on.
/// </summary>
public sealed class IngestionRunner(
    NpgsqlDataSource dataSource,
    DatasetCatalog catalog,
    FileDownloader downloader,
    IngestionOptions options,
    ILogger<IngestionRunner> logger)
{
    public const string AlreadyRunning = "already_running";
    private const long LockKey = 7_301_202_602;

    private readonly RunLog runLog = new(dataSource);
    private readonly ContractLoader loader = new(dataSource);
    private readonly EntityBuilder entities = new(dataSource);
    private readonly SignalBuilder signals = new(dataSource);

    public async Task<RunSummary> RunAsync(IngestionRequest request, CancellationToken cancellationToken)
    {
        // A session-level advisory lock held for the whole run keeps two workers from overlapping.
        await using var lockConnection = await dataSource.OpenConnectionAsync(cancellationToken);
        if (!await TryLockAsync(lockConnection, cancellationToken))
        {
            logger.LogWarning("Another ingestion run is in progress; not starting a new one");
            return new RunSummary(null, AlreadyRunning, []);
        }

        try
        {
            return await RunLockedAsync(request, cancellationToken);
        }
        finally
        {
            await using var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", lockConnection);
            unlock.Parameters.AddWithValue("key", LockKey);
            await unlock.ExecuteScalarAsync(CancellationToken.None);
        }
    }

    private async Task<RunSummary> RunLockedAsync(IngestionRequest request, CancellationToken cancellationToken)
    {
        var runId = await runLog.StartAsync(request.Trigger, cancellationToken);
        var outcomes = new List<YearOutcome>();
        try
        {
            var files = await ResolveFilesAsync(request, cancellationToken);
            var loaded = await runLog.LoadedChecksumsAsync(cancellationToken);
            var outdated = await runLog.OutdatedYearsAsync(ContractParser.Version, cancellationToken);
            logger.LogInformation("Run {RunId}: {Count} yearly files to check", runId, files.Count);

            foreach (var (file, localPath) in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!request.Force && loaded.TryGetValue(file.Year, out var sha1) && sha1 == file.Sha1 && !outdated.Contains(file.Year))
                {
                    await runLog.RecordSkippedAsync(runId, file);
                    outcomes.Add(new YearOutcome(file.Year, "skipped", null, null));
                    continue;
                }

                outcomes.Add(await LoadYearAsync(runId, file, localPath, cancellationToken));
            }

            string? error = null;
            if (outcomes.Any(o => o.Status == "loaded"))
            {
                error = await RebuildEntitiesAsync(runId, cancellationToken);

                // Signals use the entities, so they come after them and only when they succeeded.
                error ??= await RebuildSignalsAsync(runId, cancellationToken);
            }

            var status = error is null && outcomes.All(o => o.Status != "failed") ? "succeeded"
                : outcomes.Any(o => o.Status == "loaded") ? "partial"
                : "failed";
            await runLog.FinishAsync(runId, status, error);
            return new RunSummary(runId, status, outcomes);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await runLog.FinishAsync(runId, "cancelled", null);
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Run {RunId} failed", runId);
            await runLog.FinishAsync(runId, "failed", exception.Message);
            return new RunSummary(runId, "failed", outcomes);
        }
    }

    private async Task<string?> RebuildEntitiesAsync(long runId, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            var result = await entities.RebuildAsync(cancellationToken);
            await runLog.RecordEntitiesAsync(runId, clock.Elapsed);
            logger.LogInformation(
                "Rebuilt entities in {Seconds:F1} s: {Entities} entities ({New} new), {Names} spellings, {Linked} parties linked",
                clock.Elapsed.TotalSeconds, result.Entities, result.NewEntities, result.Names, result.LinkedParties);
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The contracts are loaded; the entities keep their previous state until the next run.
            logger.LogError(exception, "Rebuilding entities failed");
            return $"entities: {exception.Message}";
        }
    }

    private async Task<string?> RebuildSignalsAsync(long runId, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            var result = await signals.RebuildAsync(runId, cancellationToken);
            logger.LogInformation(
                "Computed signals in {Seconds:F1} s: {AfterLimit} direct awards after the cumulative limit, {SingleBid} tenders with one bid, {Changed} contracts changed",
                clock.Elapsed.TotalSeconds, result.DirectAwardAfterLimit, result.SingleBid, result.ContractsChanged);
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The signals keep their previous state until the next run.
            logger.LogError(exception, "Computing signals failed");
            return $"signals: {exception.Message}";
        }
    }

    private async Task<YearOutcome> LoadYearAsync(long runId, SourceFile file, string? localPath, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            var path = localPath ?? await downloader.DownloadAsync(file, options.DownloadDirectory, cancellationToken);
            logger.LogInformation("Loading {Year} ({Sha1})", file.Year, file.Sha1);

            var result = await loader.LoadAsync(runId, file.Year, ContractFileReader.ReadAsync(path, cancellationToken), cancellationToken);
            await runLog.RecordLoadedAsync(runId, file, result, clock.Elapsed);

            logger.LogInformation(
                "Loaded {Year} in {Seconds:F1} s: {Read} read, {Inserted} new, {Updated} changed, {Unchanged} unchanged ({Reparsed} re-read by a newer parser), {Missing} missing, {Rejected} rejected",
                file.Year, clock.Elapsed.TotalSeconds, result.ReadCount, result.Inserted, result.Updated, result.Unchanged, result.Reparsed, result.Missing, result.Rejected);
            return new YearOutcome(file.Year, "loaded", result, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await runLog.RecordFailedAsync(runId, file, "cancelled", clock.Elapsed);
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Loading {Year} failed; the previous data for this year is unchanged", file.Year);
            await runLog.RecordFailedAsync(runId, file, exception.Message, clock.Elapsed);
            return new YearOutcome(file.Year, "failed", null, exception.Message);
        }
    }

    private async Task<IReadOnlyList<(SourceFile File, string? LocalPath)>> ResolveFilesAsync(
        IngestionRequest request, CancellationToken cancellationToken)
    {
        IEnumerable<(SourceFile, string?)> files;
        if (request.LocalFiles is { } local)
        {
            var resolved = new List<(SourceFile, string?)>();
            foreach (var f in local)
            {
                var full = Path.GetFullPath(f.Path);
                var sha1 = await FileDownloader.Sha1Async(full, cancellationToken);
                resolved.Add((new SourceFile(f.Year, "local", new Uri(full), sha1, new FileInfo(full).Length, null), full));
            }

            files = resolved;
        }
        else
        {
            files = (await catalog.GetYearFilesAsync(options.DatasetUrl, cancellationToken)).Select(f => (f, (string?)null));
        }

        return [.. files.Where(f => request.Years.Count == 0 || request.Years.Contains(f.Item1.Year)).OrderBy(f => f.Item1.Year)];
    }

    private static async Task<bool> TryLockAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection);
        command.Parameters.AddWithValue("key", LockKey);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }
}
