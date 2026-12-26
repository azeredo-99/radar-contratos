using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Radar.Search;

namespace Radar.Alerts;

public sealed record AlertMessage(string To, string Subject, string Text, string Html, Uri? OneClickUnsubscribe = null);

/// <summary>Writes the emails, in Portuguese, as plain text and as simple HTML.</summary>
public sealed class AlertEmails(AlertOptions options, AlertTokens tokens)
{
    private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-PT");

    /// <summary>The signal names, as the web app writes them (ADR-0008).</summary>
    private static readonly Dictionary<string, string> SignalNames = new()
    {
        [Signals.DirectAwardAfterLimit] = "sinal: ajuste direto após o limite acumulado",
        [Signals.SingleBid] = "sinal: concurso com uma só proposta",
    };

    private static readonly Dictionary<string, string> CpvDivisions = ReadCpvDivisions();

    public AlertMessage Confirmation(string email, string description, string token)
    {
        var link = Web($"/alertas/confirmar#{token}");
        var days = (int)options.ConfirmationLifetime.TotalDays;
        var text = new StringBuilder()
            .AppendLine("Pediu para receber por email os contratos novos desta pesquisa:")
            .AppendLine()
            .AppendLine(description)
            .AppendLine()
            .AppendLine($"Para confirmar o alerta, abra esta ligação nos próximos {days} dias:")
            .AppendLine(link.AbsoluteUri)
            .AppendLine()
            .AppendLine($"Se não foi você, ignore este email. Sem confirmação, o pedido e o endereço são apagados ao fim de {days} dias.")
            .ToString();
        var html = Page(
            $"<p>Pediu para receber por email os contratos novos desta pesquisa:</p><p><strong>{Encode(description)}</strong></p>" +
            $"<p><a href=\"{Encode(link.AbsoluteUri)}\" style=\"color:#1757ac\">Confirmar o alerta</a> (a ligação vale {days} dias)</p>" +
            $"<p style=\"color:#5c5b57\">Se não foi você, ignore este email. Sem confirmação, o pedido e o endereço são apagados ao fim de {days} dias.</p>");
        return new AlertMessage(email, Shorten($"Confirme o alerta: {description}"), text, html);
    }

    /// <summary>The weekly email: the new contracts that match, newest first.</summary>
    public AlertMessage NewContracts(Alert alert, string description, ContractSearchResult result)
    {
        var manage = Web($"/alertas/gerir#{tokens.Manage(alert.Id)}");
        var search = Web($"/?{alert.Query}&sort=newest");
        var unsubscribe = new Uri(options.ApiUrl, $"/api/alerts/unsubscribe?token={Uri.EscapeDataString(tokens.Manage(alert.Id))}");
        var count = result.Total == 1 ? "1 contrato novo" : $"{Count(result.Total)} contratos novos";
        var rest = result.Total - result.Hits.Count;

        var text = new StringBuilder()
            .AppendLine($"{count} no Portal BASE para o seu alerta:")
            .AppendLine(description)
            .AppendLine();
        var html = new StringBuilder()
            .Append($"<p>{Encode(count)} no Portal BASE para o seu alerta:<br><strong>{Encode(description)}</strong></p>");

        foreach (var hit in result.Hits)
        {
            var link = Web($"/contratos/{hit.Id.ToString(CultureInfo.InvariantCulture)}");
            var facts = string.Join(" · ", new[]
            {
                hit.Price is { } price ? Euros(price) : null,
                hit.SignedOn is { } signed ? $"celebrado a {signed.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}" : null,
                hit.ProcedureType,
            }.Where(f => f is not null));
            // Individuals are never indexed (ADR-0004), so a contract may show only its authority.
            var parties = hit.Awardees.Count == 0 ? Names(hit.Authorities) : $"{Names(hit.Authorities)} → {Names(hit.Awardees)}";

            text.AppendLine(hit.Object ?? "(sem objeto)").AppendLine(facts).AppendLine(parties).AppendLine(link.AbsoluteUri).AppendLine();
            html.Append("<p style=\"margin:0 0 1.1em\">")
                .Append($"<a href=\"{Encode(link.AbsoluteUri)}\" style=\"color:#1757ac;font-weight:600\">{Encode(hit.Object ?? "(sem objeto)")}</a><br>")
                .Append($"{Encode(facts)}<br><span style=\"color:#5c5b57\">{Encode(parties)}</span></p>");
        }

        if (rest > 0)
        {
            var more = rest == 1 ? "Mais 1 contrato" : $"Mais {Count(rest)} contratos";
            text.AppendLine($"{more} na pesquisa: {search.AbsoluteUri}").AppendLine();
            html.Append($"<p><a href=\"{Encode(search.AbsoluteUri)}\" style=\"color:#1757ac\">{Encode(more)} na pesquisa</a></p>");
        }

        const string why = "Recebe este email porque confirmou um alerta no Radar de Contratos Públicos. Os contratos vêm dos dados abertos do Portal BASE, tal como publicados; um contrato publicado não diz nada sobre se foi bem ou mal feito.";
        text.AppendLine("--").AppendLine(why).AppendLine($"Ver ou cancelar este alerta: {manage.AbsoluteUri}");
        html.Append($"<hr style=\"border:0;border-top:1px solid #d9d6ce;margin:1.5em 0\"><p style=\"color:#5c5b57;font-size:13px\">{Encode(why)}<br>")
            .Append($"<a href=\"{Encode(manage.AbsoluteUri)}\" style=\"color:#1757ac\">Ver ou cancelar este alerta</a></p>");

        return new AlertMessage(alert.Email, Shorten($"{count}: {description}"), text.ToString(), Page(html.ToString()), unsubscribe);
    }

    /// <summary>The search in words, for example «refeições escolares» · Braga · Obras de construção.</summary>
    public static async Task<string> DescribeAsync(ContractQuery query, Func<long, Task<string?>> entityName)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(query.Text)) parts.Add($"«{query.Text.Trim()}»");
        if (query.AuthorityId is { } authority) parts.Add($"entidade adjudicante: {await entityName(authority) ?? $"n.º {authority}"}");
        if (query.AwardeeId is { } awardee) parts.Add($"adjudicatário: {await entityName(awardee) ?? $"n.º {awardee}"}");
        if (query.Municipality is { } municipality) parts.Add(municipality);
        if (query.District is { } district) parts.Add(district);
        if (query.Cpv is { } cpv) parts.Add(cpv.Length <= 2 && CpvDivisions.TryGetValue(cpv.PadLeft(2, '0'), out var area) ? area : $"CPV {cpv}");
        if (query.ProcedureType is { } procedure) parts.Add(procedure);
        if (query.Signal is { } signal) parts.Add(SignalNames.GetValueOrDefault(signal, signal));
        if (query.MinPrice is { } min && query.MaxPrice is { } max) parts.Add($"de {Euros(min)} a {Euros(max)}");
        else if (query.MinPrice is { } from) parts.Add($"a partir de {Euros(from)}");
        else if (query.MaxPrice is { } to) parts.Add($"até {Euros(to)}");
        if (query.SignedFrom is { } since && query.SignedTo is { } until) parts.Add($"celebrados de {Date(since)} a {Date(until)}");
        else if (query.SignedFrom is { } since2) parts.Add($"celebrados desde {Date(since2)}");
        else if (query.SignedTo is { } until2) parts.Add($"celebrados até {Date(until2)}");
        return parts.Count == 0 ? "todos os contratos" : string.Join(" · ", parts);
    }

    internal static string Euros(decimal value) => $"{value.ToString("#,##0.00", Portuguese).Replace('\u202f', ' ').Replace('\u00a0', ' ')} €";

    private static string Count(long value) => value.ToString("#,##0", Portuguese).Replace('\u202f', ' ').Replace('\u00a0', ' ');

    private static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string Names(IReadOnlyList<PartyHit> parties) =>
        parties.Count == 0 ? "(entidade não indicada)" : string.Join(", ", parties.Select(p => p.Name ?? "(sem nome)"));

    private Uri Web(string pathAndQuery) => new(options.PublicUrl, pathAndQuery);

    private static string Shorten(string subject) => subject.Length <= 110 ? subject : $"{subject[..107].TrimEnd()}…";

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    private static string Page(string body) =>
        "<!DOCTYPE html><html lang=\"pt-PT\"><head><meta charset=\"utf-8\"></head>" +
        "<body style=\"margin:0;padding:24px;background:#faf9f6;color:#1b1b1a;font:15px/1.5 -apple-system,'Segoe UI',Roboto,Arial,sans-serif\">" +
        "<div style=\"max-width:600px\"><p style=\"font:600 17px Georgia,serif;margin:0 0 1.2em\">Radar de Contratos Públicos</p>" +
        body + "</div></body></html>";

    private static Dictionary<string, string> ReadCpvDivisions()
    {
        using var stream = typeof(AlertEmails).Assembly.GetManifestResourceStream("Radar.Alerts.cpv-divisions.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }
}
