using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Radar.Api.Data;
using Radar.Search;

namespace Radar.Api.Endpoints;

public sealed class ContractSearchParameters
{
    [FromQuery(Name = "q")] public string? Text { get; init; }
    [FromQuery] public string? Cpv { get; init; }
    [FromQuery] public string? District { get; init; }
    [FromQuery] public string? Municipality { get; init; }
    [FromQuery(Name = "procedure")] public string? ProcedureType { get; init; }
    [FromQuery] public decimal? MinPrice { get; init; }
    [FromQuery] public decimal? MaxPrice { get; init; }
    [FromQuery(Name = "from")] public DateOnly? SignedFrom { get; init; }
    [FromQuery(Name = "to")] public DateOnly? SignedTo { get; init; }
    [FromQuery(Name = "authority")] public long? AuthorityId { get; init; }
    [FromQuery(Name = "awardee")] public long? AwardeeId { get; init; }
    /// <summary>relevance, newest, oldest, priceHigh or priceLow, in any case.</summary>
    [FromQuery] public string? Sort { get; init; }
    [FromQuery] public int? Page { get; init; }
    [FromQuery] public int? PageSize { get; init; }
}

public sealed record PartyView(string Role, string? Name, string? Nif, string? Country, bool IsIndividual, long? EntityId, string? EntityName);

public sealed record ChangeView(long RunId, string Field, JsonElement? OldValue, JsonElement? NewValue);

public sealed record ContractView(
    long Id,
    string? Object,
    string? Description,
    string? ProcedureType,
    string[] ContractTypes,
    DateOnly? PublishedOn,
    DateOnly? SignedOn,
    DateOnly? AwardDecidedOn,
    DateOnly? ClosedOn,
    decimal? Price,
    decimal? BasePrice,
    decimal? EffectivePrice,
    int? ExecutionDays,
    string? MainCpv,
    string[] CpvCodes,
    string[] Places,
    string? Regime,
    string? LegalBasis,
    bool? Centralised,
    string? Status,
    string[] Problems,
    bool MissingFromLatestFile,
    IReadOnlyList<PartyView> Authorities,
    IReadOnlyList<PartyView> Awardees,
    IReadOnlyList<ChangeView> Changes,
    JsonNode Published,
    string SourceUrl,
    IReadOnlyList<SignalView> Signals);

/// <summary>A signal of the contract (RF-10) and the facts behind it.</summary>
public sealed record SignalView(string Code, JsonElement Details);

internal sealed record StoredSignal(string Signal, string Details);

public static partial class ContractEndpoints
{
    public static void MapContractEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/contracts").WithTags("Contracts");

        // The parameters object documents the query in OpenAPI; the search itself is read by the same
        // parser that reads saved alerts, so both understand a search the same way.
        group.MapGet("", async Task<IResult> ([AsParameters] ContractSearchParameters _, HttpRequest request, ContractSearch search, CancellationToken ct) =>
        {
            var (query, errors) = ContractQueryParser.Parse(request.Query.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value.ToString())));
            if (errors.Count > 0)
            {
                return TypedResults.ValidationProblem(errors);
            }

            return TypedResults.Ok(await search.SearchAsync(query, ct));
        })
        .WithSummary("Search contracts by text and filters, with counts per procedure, district, CPV division and year.");

        group.MapGet("/{id:long}", async Task<IResult> (long id, RadarDb db, CancellationToken ct) =>
            await GetAsync(db, id, ct) is { } contract ? TypedResults.Ok(contract) : TypedResults.NotFound())
        .WithSummary("One contract: cleaned fields, parties, field changes between versions, and the record as published.");
    }

    internal static async Task<ContractView?> GetAsync(RadarDb db, long id, CancellationToken ct)
    {
        var contract = await db.Contracts.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (contract is null)
        {
            return null;
        }

        var parties = await (
            from p in db.ContractParties.AsNoTracking()
            where p.ContractId == id
            join e in db.Entities on p.EntityId equals e.Id into linked
            from e in linked.DefaultIfEmpty()
            orderby p.Role, p.Position
            select new { Party = p, EntityName = e != null ? e.DisplayName : null }).ToListAsync(ct);

        var changes = await db.ContractChanges.AsNoTracking()
            .Where(c => c.ContractId == id)
            .OrderBy(c => c.RunId).ThenBy(c => c.Field)
            .ToListAsync(ct);

        var signals = await db.Database.SqlQuery<StoredSignal>(
            $"SELECT signal AS \"Signal\", details::text AS \"Details\" FROM contract_signals WHERE contract_id = {id} ORDER BY signal")
            .ToListAsync(ct);

        // Individuals keep their name, as published, but not their tax number (ADR-0004).
        var views = parties.Select(x => new PartyView(
            x.Party.Role, x.Party.Name, x.Party.IsIndividual ? null : x.Party.Nif, x.Party.Country,
            x.Party.IsIndividual, x.Party.EntityId, x.EntityName)).ToList();

        return new ContractView(
            contract.Id, contract.Object, contract.Description, contract.ProcedureType, contract.ContractTypes,
            contract.PublishedOn, contract.SignedOn, contract.AwardDecidedOn, contract.ClosedOn,
            contract.Price, contract.BasePrice, contract.EffectivePrice, contract.ExecutionDays,
            contract.MainCpv, contract.CpvCodes, contract.Places, contract.Regime, contract.LegalBasis,
            contract.Centralised, contract.Status, contract.Problems, contract.MissingSinceRunId is not null,
            [.. views.Where(p => p.Role == "authority")],
            [.. views.Where(p => p.Role == "awardee")],
            [.. changes.Select(c => new ChangeView(c.RunId, c.Field, Element(c.OldValue), Element(c.NewValue)))],
            Redact(contract.Raw),
            SourceUrl(contract.Id),
            [.. signals.Select(s => new SignalView(s.Signal, JsonDocument.Parse(s.Details).RootElement.Clone()))]);
    }

    public static string SourceUrl(long id) => $"https://www.base.gov.pt/Base4/pt/detalhe/?type=contratos&id={id}";

    /// <summary>
    /// The record as published, without the tax numbers of individuals: removed from the awardee
    /// list, and masked in the free-text lists of bidders and invited entities.
    /// </summary>
    internal static JsonNode Redact(string raw)
    {
        var record = JsonNode.Parse(raw)!;
        if (record["adjudicatarios"] is JsonArray awardees)
        {
            foreach (var awardee in awardees.OfType<JsonObject>())
            {
                var nif = awardee["nifEntContrato"]?.GetValue<string>()?.Trim();
                if (nif is not null && IndividualNif().IsMatch(nif))
                {
                    awardee["nifEntContrato"] = null;
                }
            }
        }

        foreach (var field in new[] { "concorrentes", "entidadesConvidadas" })
        {
            if (record[field] is JsonArray list)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    if (list[i] is JsonValue value && value.TryGetValue<string>(out var text))
                    {
                        list[i] = IndividualNifInText().Replace(text, "*********");
                    }
                }
            }
        }

        return record;
    }

    private static JsonElement? Element(string? json) => json is null ? null : JsonDocument.Parse(json).RootElement.Clone();

    [GeneratedRegex(@"^(?:[123]\d{8}|45\d{7})$")]
    private static partial Regex IndividualNif();

    [GeneratedRegex(@"(?<!\d)(?:[123]\d{8}|45\d{7})(?!\d)")]
    private static partial Regex IndividualNifInText();
}
