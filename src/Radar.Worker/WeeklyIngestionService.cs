using Radar.Alerts;
using Radar.Ingestion;
using Radar.Search;

namespace Radar.Worker;

/// <summary>Runs the ingestion, the search indexing and the alerts once a week, and optionally once at startup.</summary>
public sealed class WeeklyIngestionService(
    IServiceProvider services,
    WeeklySchedule schedule,
    TimeProvider time,
    ILogger<WeeklyIngestionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (schedule.RunOnStartup)
        {
            await RunOnceAsync("startup", stoppingToken);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var next = schedule.NextAfter(time.GetUtcNow());
            logger.LogInformation("Next ingestion run at {Next:O}", next);
            await Task.Delay(next - time.GetUtcNow(), time, stoppingToken);
            await RunOnceAsync("schedule", stoppingToken);
        }
    }

    private async Task RunOnceAsync(string trigger, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = services.CreateAsyncScope();
            var runner = scope.ServiceProvider.GetRequiredService<IngestionRunner>();
            var summary = await runner.RunAsync(new IngestionRequest { Trigger = trigger }, stoppingToken);
            logger.LogInformation("Ingestion run {RunId} finished: {Status}", summary.RunId, summary.Status);

            // The search index follows the database; if this fails, the next run catches up.
            if (summary.Status is "succeeded" or "partial")
            {
                await scope.ServiceProvider.GetRequiredService<ContractIndexer>().IndexChangesAsync(stoppingToken);

                // Only after indexing, so the alerts search what this run loaded.
                if (summary.RunId is { } runId && scope.ServiceProvider.GetService<AlertSender>() is { } alerts)
                {
                    await alerts.SendForRunAsync(runId, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutting down; the run is recorded as cancelled
        }
        catch (Exception exception)
        {
            // keep the schedule alive: the next week's run may succeed
            logger.LogError(exception, "Ingestion run failed");
        }
    }
}
