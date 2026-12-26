using System.Globalization;
using System.Text.Json.Nodes;

namespace Radar.Search;

public enum ContractSort
{
    Relevance,
    Newest,
    Oldest,
    PriceHigh,
    PriceLow,
}

public sealed record ContractQuery
{
    public const int MaxPageSize = 50;
    public const int MaxResultWindow = 10_000;

    public string? Text { get; init; }

    /// <summary>A CPV code or any prefix of one: «45» for construction, «45233» for road works.</summary>
    public string? Cpv { get; init; }

    public string? District { get; init; }
    public string? Municipality { get; init; }
    public string? ProcedureType { get; init; }
    public decimal? MinPrice { get; init; }
    public decimal? MaxPrice { get; init; }
    public DateOnly? SignedFrom { get; init; }
    public DateOnly? SignedTo { get; init; }
    public long? AuthorityId { get; init; }
    public long? AwardeeId { get; init; }

    /// <summary>Only contracts with this signal (RF-10), for example single_bid.</summary>
    public string? Signal { get; init; }
    public ContractSort? Sort { get; init; }

    /// <summary>Only contracts first loaded after this ingestion run (alerts).</summary>
    public long? NewAfterRun { get; init; }

    /// <summary>Only contracts first loaded in this ingestion run or before it (alerts).</summary>
    public long? NewUpToRun { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;

    /// <summary>Problems with the query, in words a user can act on. Empty when the query is valid.</summary>
    public IReadOnlyDictionary<string, string> Validate()
    {
        var errors = new Dictionary<string, string>();
        if (Page < 1)
        {
            errors["page"] = "The page starts at 1.";
        }

        if (PageSize is < 1 or > MaxPageSize)
        {
            errors["pageSize"] = $"The page size goes from 1 to {MaxPageSize}.";
        }

        if (Page >= 1 && PageSize is >= 1 and <= MaxPageSize && Page * PageSize > MaxResultWindow)
        {
            errors["page"] = $"Only the first {MaxResultWindow} results can be paged through. Narrow the search instead.";
        }

        if (MinPrice > MaxPrice)
        {
            errors["minPrice"] = "The minimum price is above the maximum.";
        }

        if (SignedFrom > SignedTo)
        {
            errors["signedFrom"] = "The start date is after the end date.";
        }

        if (Signal is { } signal && !Signals.Codes.Contains(signal))
        {
            errors["signal"] = $"Signals are {string.Join(", ", Signals.Codes)}.";
        }

        if (Cpv is { } cpv && !cpv.All(c => char.IsAsciiDigit(c) || c == '-'))
        {
            errors["cpv"] = "A CPV code has only digits and a dash, for example 45233140-2.";
        }

        return errors;
    }
}

public sealed record PartyHit(long? EntityId, string? Name);

public sealed record ContractHit(
    long Id,
    string? Object,
    string? ProcedureType,
    string? MainCpv,
    DateOnly? SignedOn,
    decimal? Price,
    IReadOnlyList<string> Municipalities,
    IReadOnlyList<PartyHit> Authorities,
    IReadOnlyList<PartyHit> Awardees,
    IReadOnlyList<string> Highlights,
    IReadOnlyList<string> Signals);

public sealed record FacetValue(string Value, long Count);

/// <summary>The signal codes (RF-10). Their definitions are in docs/adr/0008-signals.md.</summary>
public static class Signals
{
    public const string DirectAwardAfterLimit = "direct_award_after_limit";
    public const string SingleBid = "single_bid";

    public static readonly string[] Codes = [DirectAwardAfterLimit, SingleBid];
}

public sealed record ContractSearchResult(
    long Total,
    decimal TotalValue,
    int Page,
    int PageSize,
    IReadOnlyList<ContractHit> Hits,
    IReadOnlyDictionary<string, IReadOnlyList<FacetValue>> Facets);

/// <summary>Builds and runs contract searches against the alias.</summary>
public sealed class ContractSearch(ElasticsearchClient elastic, SearchOptions options)
{
    private static readonly (string Name, string Field, int Size)[] FacetFields =
    [
        ("procedureType", "procedure_type", 15),
        ("district", "districts", 30),
        ("cpvDivision", "cpv_division", 50),
        ("year", "year", 30),
        ("signal", "signals", 10),
    ];

    public async Task<ContractSearchResult> SearchAsync(ContractQuery query, CancellationToken cancellationToken)
    {
        var response = await elastic.SendAsync(HttpMethod.Post, $"/{options.Alias}/_search", BuildRequest(query), cancellationToken);
        return Read(query, response);
    }

    internal static JsonObject BuildRequest(ContractQuery q)
    {
        var filters = new JsonArray();
        if (!string.IsNullOrWhiteSpace(q.Cpv))
        {
            filters.Add(Leaf("prefix", "main_cpv", q.Cpv.Trim()));
        }

        AddTerm(filters, "districts", q.District);
        AddTerm(filters, "municipalities", q.Municipality);
        AddTerm(filters, "procedure_type", q.ProcedureType);
        AddTerm(filters, "authorities.entity_id", q.AuthorityId);
        AddTerm(filters, "awardees.entity_id", q.AwardeeId);
        AddTerm(filters, "signals", q.Signal);

        if (q.NewAfterRun is not null || q.NewUpToRun is not null)
        {
            var range = new JsonObject();
            if (q.NewAfterRun is { } after) range["gt"] = after;
            if (q.NewUpToRun is { } upTo) range["lte"] = upTo;
            filters.Add(Leaf("range", "first_seen_run", range));
        }

        if (q.MinPrice is not null || q.MaxPrice is not null)
        {
            var range = new JsonObject();
            if (q.MinPrice is { } min) range["gte"] = min;
            if (q.MaxPrice is { } max) range["lte"] = max;
            filters.Add(Leaf("range", "price", range));
        }

        if (q.SignedFrom is not null || q.SignedTo is not null)
        {
            var range = new JsonObject();
            if (q.SignedFrom is { } from) range["gte"] = Date(from);
            if (q.SignedTo is { } to) range["lte"] = Date(to);
            filters.Add(Leaf("range", "signed_on", range));
        }

        var hasText = !string.IsNullOrWhiteSpace(q.Text);
        var boolQuery = new JsonObject { ["filter"] = filters };
        if (hasText)
        {
            boolQuery["must"] = new JsonObject
            {
                ["multi_match"] = new JsonObject
                {
                    ["query"] = q.Text!.Trim(),
                    ["type"] = "cross_fields",
                    ["operator"] = "and",
                    ["fields"] = new JsonArray("object^3", "description", "authorities.name^2", "awardees.name^2"),
                },
            };
        }

        var aggregations = new JsonObject { ["total_value"] = new JsonObject { ["sum"] = new JsonObject { ["field"] = "price" } } };
        foreach (var (name, field, size) in FacetFields)
        {
            aggregations[name] = new JsonObject { ["terms"] = new JsonObject { ["field"] = field, ["size"] = size } };
        }

        return new JsonObject
        {
            ["query"] = new JsonObject { ["bool"] = boolQuery },
            ["from"] = (q.Page - 1) * q.PageSize,
            ["size"] = q.PageSize,
            ["track_total_hits"] = true,
            ["sort"] = Sort(q.Sort ?? (hasText ? ContractSort.Relevance : ContractSort.Newest)),
            ["_source"] = new JsonArray("id", "object", "procedure_type", "main_cpv", "signed_on", "price", "municipalities", "authorities", "awardees", "signals"),
            ["highlight"] = new JsonObject
            {
                ["fields"] = new JsonObject { ["object"] = new JsonObject(), ["description"] = new JsonObject() },
                ["pre_tags"] = new JsonArray("<mark>"),
                ["post_tags"] = new JsonArray("</mark>"),
            },
            ["aggs"] = aggregations,
        };
    }

    private static JsonArray Sort(ContractSort sort) => sort switch
    {
        ContractSort.Relevance => new JsonArray("_score", By("signed_on", "desc"), By("id", "desc")),
        ContractSort.Newest => new JsonArray(By("signed_on", "desc"), By("id", "desc")),
        ContractSort.Oldest => new JsonArray(By("signed_on", "asc"), By("id", "asc")),
        ContractSort.PriceHigh => new JsonArray(By("price", "desc"), By("id", "desc")),
        ContractSort.PriceLow => new JsonArray(By("price", "asc"), By("id", "asc")),
        _ => throw new ArgumentOutOfRangeException(nameof(sort)),
    };

    private static JsonObject By(string field, string order) =>
        new() { [field] = new JsonObject { ["order"] = order, ["missing"] = "_last" } };

    private static ContractSearchResult Read(ContractQuery query, JsonNode response)
    {
        var hits = new List<ContractHit>();
        foreach (var hit in response["hits"]!["hits"]!.AsArray())
        {
            var source = hit!["_source"]!;
            var highlights = new List<string>();
            if (hit["highlight"] is JsonObject highlight)
            {
                highlights.AddRange(highlight.SelectMany(field => field.Value!.AsArray().Select(h => h!.GetValue<string>())));
            }

            hits.Add(new ContractHit(
                source["id"]!.GetValue<long>(),
                source["object"]?.GetValue<string>(),
                source["procedure_type"]?.GetValue<string>(),
                source["main_cpv"]?.GetValue<string>(),
                source["signed_on"] is { } signed ? DateOnly.ParseExact(signed.GetValue<string>(), "yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
                source["price"]?.GetValue<decimal>(),
                [.. (source["municipalities"]?.AsArray() ?? []).Select(m => m!.GetValue<string>())],
                Parties(source["authorities"]),
                Parties(source["awardees"]),
                highlights,
                [.. (source["signals"]?.AsArray() ?? []).Select(m => m!.GetValue<string>())]));
        }

        var aggregations = response["aggregations"]!;
        var facets = new Dictionary<string, IReadOnlyList<FacetValue>>();
        foreach (var (name, _, _) in FacetFields)
        {
            facets[name] = [.. aggregations[name]!["buckets"]!.AsArray().Select(b => new FacetValue(
                b!["key_as_string"]?.GetValue<string>() ?? b["key"]!.ToString(),
                b["doc_count"]!.GetValue<long>()))];
        }

        return new ContractSearchResult(
            response["hits"]!["total"]!["value"]!.GetValue<long>(),
            Math.Round(aggregations["total_value"]!["value"]!.GetValue<decimal>(), 2),
            query.Page,
            query.PageSize,
            hits,
            facets);
    }

    private static IReadOnlyList<PartyHit> Parties(JsonNode? parties) =>
        [.. (parties?.AsArray() ?? []).Select(p => new PartyHit(p!["entity_id"]?.GetValue<long>(), p["name"]?.GetValue<string>()))];

    private static void AddTerm(JsonArray filters, string field, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            filters.Add(Leaf("term", field, value.Trim()));
        }
    }

    private static void AddTerm(JsonArray filters, string field, long? value)
    {
        if (value is { } number)
        {
            filters.Add(Leaf("term", field, number));
        }
    }

    private static JsonObject Leaf(string kind, string field, JsonNode? value) =>
        new() { [kind] = new JsonObject { [field] = value } };

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
