using Microsoft.Extensions.Logging;
using Radar.Search;

namespace Radar.Alerts;

public sealed record AlertRunResult(int Alerts, int Sent, int NothingNew, int Failed, int Skipped, int UnconfirmedDeleted);

/// <summary>
/// After a run has been indexed, sends each confirmed alert at most one email listing the contracts
/// first loaded since its previous email (RF-09, CA-08).
/// </summary>
public sealed class AlertSender(
    AlertStore store, ContractSearch search, AlertEmails emails, IAlertMailer mailer, AlertOptions options, ILogger<AlertSender> logger)
{
    public async Task<AlertRunResult> SendForRunAsync(long runId, CancellationToken cancellationToken)
    {
        var unconfirmed = await store.DeleteUnconfirmedAsync(cancellationToken);
        var due = await store.DueAsync(runId, cancellationToken);
        int sent = 0, nothingNew = 0, failed = 0, skipped = 0;

        foreach (var alert in due)
        {
            if (!await store.ClaimAsync(alert.Id, runId, cancellationToken))
            {
                skipped++;
                continue;
            }

            try
            {
                var (query, errors) = ContractQueryParser.Parse(alert.Query);
                if (errors.Count > 0)
                {
                    throw new InvalidOperationException($"The saved search no longer reads: {string.Join(", ", errors.Keys)}");
                }

                // New for this alert: first loaded after its last email, up to this run.
                var result = await search.SearchAsync(query with
                {
                    NewAfterRun = alert.LastRunId,
                    NewUpToRun = runId,
                    Sort = ContractSort.Newest,
                    Page = 1,
                    PageSize = options.MaxContractsPerEmail,
                }, cancellationToken);

                if (result.Total == 0)
                {
                    await store.FinishAsync(alert.Id, runId, "nothing_new", 0, null, cancellationToken);
                    nothingNew++;
                    continue;
                }

                var description = await AlertEmails.DescribeAsync(query, id => store.EntityNameAsync(id, cancellationToken));
                await mailer.SendAsync(emails.NewContracts(alert, description, result), cancellationToken);
                await store.FinishAsync(alert.Id, runId, "sent", result.Total, null, cancellationToken);
                sent++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Alert {Alert} failed for run {Run}", alert.Id, runId);
                await store.FinishAsync(alert.Id, runId, "failed", 0, exception.Message, CancellationToken.None);
                failed++;
            }
        }

        logger.LogInformation(
            "Alerts for run {Run}: {Sent} sent, {NothingNew} with nothing new, {Failed} failed, {Skipped} already handled; {Unconfirmed} unconfirmed deleted",
            runId, sent, nothingNew, failed, skipped, unconfirmed);
        return new AlertRunResult(due.Count, sent, nothingNew, failed, skipped, unconfirmed);
    }
}
