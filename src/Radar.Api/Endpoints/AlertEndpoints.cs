using Radar.Alerts;
using Radar.Search;

namespace Radar.Api.Endpoints;

public sealed record CreateAlertRequest(string? Email, string? Query);

public sealed record TokenRequest(string? Token);

/// <summary>An alert as its owner sees it. The address is partly hidden, as the link may be forwarded.</summary>
public sealed record AlertView(long Id, string Email, string Query, string Description, bool Confirmed, DateTimeOffset CreatedAt, DateTimeOffset? ConfirmedAt);

public static class AlertEndpoints
{
    private const int MaxQueryLength = 1_000;

    public static void MapAlertEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/alerts").WithTags("Alerts");

        group.MapPost("", async Task<IResult> (CreateAlertRequest request, AlertStore store, AlertEmails emails, IAlertMailer mailer, ILogger<AlertStore> logger, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            var email = SmtpAlertMailer.Normalise(request.Email);
            if (email is null)
            {
                errors["email"] = ["Write an email address such as nome@exemplo.pt."];
            }

            var query = request.Query is { Length: <= MaxQueryLength } text ? ContractQueryParser.Normalise(text) : "";
            var (parsed, queryErrors) = ContractQueryParser.Parse(query);
            if (query.Length == 0)
            {
                errors["query"] = ["Choose at least one word or filter: an alert for every contract would be thousands a week."];
            }

            foreach (var (field, messages) in queryErrors)
            {
                errors[field] = messages;
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var (outcome, alertId, token) = await store.CreateAsync(email!, query, ct);
            if (outcome == CreateOutcome.TooManyAlerts)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["limit"] = ["This address has the most alerts allowed. Cancel one to create another."] });
            }

            if (outcome == CreateOutcome.SendConfirmation)
            {
                var description = await AlertEmails.DescribeAsync(parsed, id => store.EntityNameAsync(id, ct));
                try
                {
                    await mailer.SendAsync(emails.Confirmation(email!, description, token!), ct);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // Without the email the alert can never be confirmed: remove it, so a retry starts clean.
                    logger.LogError(exception, "Could not send the confirmation for alert {Alert}", alertId);
                    await store.DeleteUnconfirmedAsync(alertId, CancellationToken.None);
                    return Results.Problem(title: "Email unavailable", detail: "The confirmation email could not be sent. Try again later.", statusCode: 503);
                }
            }

            // The same answer whether the alert is new or not, so the API doesn't reveal who has alerts.
            return Results.Accepted(value: new { message = "If the address is right, a confirmation email is on its way." });
        })
        .RequireRateLimiting("alerts")
        .WithSummary("Asks for an alert: sends an email with a link that confirms it. Nothing is sent until then.");

        group.MapPost("/confirm", async Task<IResult> (TokenRequest request, AlertStore store, CancellationToken ct) =>
            request.Token is { Length: > 0 and <= 100 } token && await store.ConfirmAsync(token, ct) is { } alert
                ? Results.Ok(await ViewAsync(alert, store, ct))
                : NotFound())
        .WithSummary("Confirms an alert with the token from its confirmation email.");

        group.MapPost("/manage", async Task<IResult> (TokenRequest request, AlertStore store, AlertTokens tokens, CancellationToken ct) =>
            tokens.ReadManage(request.Token) is { } id && await store.FindAsync(id, ct) is { } alert
                ? Results.Ok(await ViewAsync(alert, store, ct))
                : NotFound())
        .WithSummary("Shows an alert, with the token from the link at the end of each alert email.");

        group.MapPost("/cancel", async Task<IResult> (TokenRequest request, AlertStore store, AlertTokens tokens, CancellationToken ct) =>
            tokens.ReadManage(request.Token) is { } id && await store.DeleteAsync(id, ct)
                ? Results.NoContent()
                : NotFound())
        .WithSummary("Cancels an alert and deletes its email address.");

        // RFC 8058: the mail app posts here when its unsubscribe button is pressed.
        group.MapPost("/unsubscribe", async Task<IResult> (string? token, AlertStore store, AlertTokens tokens, CancellationToken ct) =>
        {
            if (tokens.ReadManage(token) is { } id)
            {
                await store.DeleteAsync(id, ct);
            }

            return Results.Ok();
        })
        .DisableAntiforgery()
        .WithSummary("One-click unsubscribe from a mail app. Always answers 200.");
    }

    private static IResult NotFound() =>
        Results.Problem(title: "Alert not found", detail: "The link is wrong, has expired, or the alert was cancelled.", statusCode: 404);

    private static async Task<AlertView> ViewAsync(Alert alert, AlertStore store, CancellationToken ct)
    {
        var (query, _) = ContractQueryParser.Parse(alert.Query);
        var description = await AlertEmails.DescribeAsync(query, id => store.EntityNameAsync(id, ct));
        return new AlertView(alert.Id, Mask(alert.Email), alert.Query, description, alert.ConfirmedAt is not null, alert.CreatedAt, alert.ConfirmedAt);
    }

    /// <summary>gui@example.pt becomes g•••@example.pt.</summary>
    internal static string Mask(string email)
    {
        var at = email.LastIndexOf('@');
        return at <= 0 ? "•••" : $"{email[0]}•••{email[at..]}";
    }
}
