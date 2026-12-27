using System.Net;
using System.Text.Json;
using Radar.Api.Tests.Support;
using static Radar.Api.Tests.Support.ApiFixture;
using static Radar.Ingestion.Tests.Support.SampleContracts;

namespace Radar.Api.Tests;

/// <summary>The endpoints that read from PostgreSQL: one contract, entities, status and data quality.</summary>
[Collection(SearchCollection.Name)]
public sealed class ReadEndpointTests(SearchFixture search) : IAsyncLifetime
{
    private ApiFixture api = null!;
    private HttpClient client = null!;

    public async Task InitializeAsync()
    {
        api = await search.ApiAsync();
        client = api.Client;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<JsonElement> Get(string path)
    {
        var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    [Fact]
    public async Task A_contract_has_its_fields_parties_and_a_link_to_the_source()
    {
        var contract = await Get("/api/contracts/2");

        Assert.Equal("Reparação de estradas municipais", contract.GetProperty("object").GetString());
        Assert.Equal("2025-06-10", contract.GetProperty("signedOn").GetString());
        Assert.Equal(250_000m, contract.GetProperty("price").GetDecimal());
        Assert.Equal(RoadsCompanyNif, contract.GetProperty("awardees")[0].GetProperty("nif").GetString());
        Assert.Equal("Construções Exemplo, S.A.", contract.GetProperty("awardees")[0].GetProperty("entityName").GetString());
        Assert.Equal(AuthorityNif, contract.GetProperty("authorities")[0].GetProperty("nif").GetString());
        Assert.Equal("https://www.base.gov.pt/Base4/pt/detalhe/?type=contratos&id=2", contract.GetProperty("sourceUrl").GetString());
        Assert.Equal("2", contract.GetProperty("published").GetProperty("idcontrato").GetString());
    }

    // ADR-0008: the signals come from the ingestion run, through to the contract, the entity, search and the totals.
    [Fact]
    public async Task A_signal_shows_on_its_contract_and_entity_and_in_search()
    {
        var signals = (await Get("/api/contracts/2")).GetProperty("signals");
        Assert.Equal("single_bid", signals[0].GetProperty("code").GetString());
        Assert.Equal(1, signals[0].GetProperty("details").GetProperty("bidders").GetInt32());
        Assert.Equal(0, (await Get("/api/contracts/1")).GetProperty("signals").GetArrayLength());

        var company = (await Get($"/api/entities?q={RoadsCompanyNif}"))[0].GetProperty("id").GetInt64();
        var entitySignals = (await Get($"/api/entities/{company}")).GetProperty("signals");
        Assert.Equal("awardee|single_bid|1", string.Join("|",
            entitySignals[0].GetProperty("role").GetString(), entitySignals[0].GetProperty("signal").GetString(), entitySignals[0].GetProperty("contracts").GetInt32()));

        var found = await Get("/api/contracts?signal=single_bid");
        Assert.Equal(1, found.GetProperty("total").GetInt64());
        Assert.Equal("single_bid", found.GetProperty("hits")[0].GetProperty("signals")[0].GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/contracts?signal=suspicious")).StatusCode);
    }

    [Fact]
    public async Task Each_signal_has_how_many_contracts_it_looked_at_and_found()
    {
        var summaries = (await Get("/api/signals")).EnumerateArray().ToDictionary(s => s.GetProperty("code").GetString()!);

        Assert.Equal(["direct_award_after_limit", "single_bid"], summaries.Keys.Order());
        var singleBid = summaries["single_bid"];
        Assert.Equal("1|1", $"{singleBid.GetProperty("evaluated").GetInt32()}|{singleBid.GetProperty("flagged").GetInt32()}");
        Assert.Equal(2025, singleBid.GetProperty("byYear")[0].GetProperty("year").GetInt32());

        // Only contract 1 is evaluated: contract 3 went to an individual and contract 4 to someone without a NIF.
        Assert.Equal("1|0", $"{summaries["direct_award_after_limit"].GetProperty("evaluated").GetInt32()}|{summaries["direct_award_after_limit"].GetProperty("flagged").GetInt32()}");
    }

    // ADR-0004: an individual's name is shown as published, on the contract only, without the tax number.
    [Fact]
    public async Task A_contract_with_an_individual_shows_the_name_but_not_the_tax_number()
    {
        var contract = await Get("/api/contracts/3");
        var awardee = contract.GetProperty("awardees")[0];

        Assert.Equal(IndividualName, awardee.GetProperty("name").GetString());
        Assert.True(awardee.GetProperty("isIndividual").GetBoolean());
        Assert.Equal(JsonValueKind.Null, awardee.GetProperty("nif").ValueKind);
        Assert.Equal(JsonValueKind.Null, awardee.GetProperty("entityId").ValueKind);

        var published = contract.GetProperty("published");
        Assert.Equal(JsonValueKind.Null, published.GetProperty("adjudicatarios")[0].GetProperty("nifEntContrato").ValueKind);
        Assert.Equal($"*********-{IndividualName}", published.GetProperty("concorrentes")[0].GetString());
        Assert.DoesNotContain(IndividualNif, contract.GetRawText());
    }

    [Fact]
    public async Task An_unknown_contract_is_not_found()
    {
        var response = await client.GetAsync("/api/contracts/999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("camara exemplo")]  // no accent
    [InlineData("CÂMARA")]
    [InlineData("municipal de ex")]
    [InlineData(AuthorityNif)]
    public async Task Finds_an_entity_by_any_spelling_or_its_nif(string q)
    {
        var entities = await Get($"/api/entities?q={Uri.EscapeDataString(q)}");

        var entity = Assert.Single(entities.EnumerateArray());
        Assert.Equal("Câmara Municipal de Exemplo", entity.GetProperty("name").GetString());
        Assert.Equal(4, entity.GetProperty("authorityContracts").GetInt32());
    }

    [Theory]
    [InlineData(IndividualName)]
    [InlineData(NoNifName)]
    [InlineData(IndividualNif)]
    public async Task Individuals_are_not_entities(string q)
    {
        Assert.Empty((await Get($"/api/entities?q={Uri.EscapeDataString(q)}")).EnumerateArray());
    }

    [Fact]
    public async Task Entity_search_needs_three_characters()
    {
        var response = await client.GetAsync("/api/entities?q=ca");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task An_entity_has_totals_by_year_and_procedure_and_its_main_counterparts()
    {
        var id = (await Get($"/api/entities?q={AuthorityNif}"))[0].GetProperty("id").GetInt64();
        var entity = await Get($"/api/entities/{id}");

        Assert.Equal(4, entity.GetProperty("asAuthority").GetProperty("contracts").GetInt32());
        Assert.Equal(264_700m, entity.GetProperty("asAuthority").GetProperty("value").GetDecimal());
        Assert.Equal("authority:2025:1:250000,authority:2026:3:14700", string.Join(",",
            entity.GetProperty("byYear").EnumerateArray().Select(y =>
                $"{y.GetProperty("role").GetString()}:{y.GetProperty("year").GetInt32()}:{y.GetProperty("contracts").GetInt32()}:{y.GetProperty("value").GetDecimal():0}")));
        Assert.Equal(2, entity.GetProperty("byProcedure").GetArrayLength());
        Assert.Equal("72:3,45:1", string.Join(",", entity.GetProperty("byCpvDivision").EnumerateArray()
            .Select(c => $"{c.GetProperty("cpvDivision").GetString()}:{c.GetProperty("contracts").GetInt32()}")));

        // Its suppliers are the two companies; the two individuals are never listed.
        var suppliers = entity.GetProperty("topAwardees").EnumerateArray().Select(a => a.GetProperty("name").GetString()).Order().ToArray();
        Assert.Equal(new[] { "Construções Exemplo, S.A.", "Exemplo Informática, Lda." }, suppliers);
        Assert.Empty(entity.GetProperty("topAuthorities").EnumerateArray());
    }

    [Fact]
    public async Task An_unknown_entity_is_not_found()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/entities/999999")).StatusCode);
    }

    // RF-08: the date of the data is always visible.
    [Fact]
    public async Task Status_says_when_the_data_was_loaded_and_indexed()
    {
        var status = await Get("/api/status");

        Assert.Equal("succeeded", status.GetProperty("lastSuccessfulRun").GetProperty("status").GetString());
        Assert.Equal(4, status.GetProperty("contracts").GetInt64());
        Assert.Equal("2025,2026", string.Join(",", status.GetProperty("years").EnumerateArray().Select(y => y.GetProperty("year").GetInt32())));
        Assert.Equal(4, status.GetProperty("search").GetProperty("documents").GetInt64());
    }

    [Fact]
    public async Task Quality_counts_the_problems_of_each_year_and_explains_them()
    {
        var quality = await Get("/api/quality");

        Assert.Equal(1, quality.GetProperty("totals").GetProperty("awardee_missing_nif").GetInt32());
        Assert.True(quality.GetProperty("definitions").TryGetProperty("awardee_missing_nif", out _));
        Assert.Equal(2, quality.GetProperty("years").GetArrayLength());
    }

    [Fact]
    public async Task Health_checks_both_stores()
    {
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Too_many_requests_from_one_client_are_refused()
    {
        await using var limited = api.Factory(perMinute: 2);
        using var limitedClient = limited.CreateClient();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            statuses.Add((await limitedClient.GetAsync("/api/status")).StatusCode);
        }

        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests }, statuses);
        Assert.Equal(HttpStatusCode.OK, (await limitedClient.GetAsync("/health")).StatusCode); // health is never limited
    }

    [Theory]
    [InlineData(true, HttpStatusCode.OK)]       // behind the proxy, each visitor has their own limit
    [InlineData(false, HttpStatusCode.TooManyRequests)] // otherwise the header is ignored: it could be forged
    public async Task Behind_the_proxy_the_limit_is_per_visitor(bool trusted, HttpStatusCode secondVisitor)
    {
        await using var limited = api.Factory(perMinute: 1).WithWebHostBuilder(web => web.UseSetting("Proxy:Trusted", trusted ? "true" : "false"));
        using var client = limited.CreateClient();

        async Task<HttpStatusCode> From(string address)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/status");
            request.Headers.Add("X-Forwarded-For", address);
            return (await client.SendAsync(request)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await From("198.51.100.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await From("198.51.100.1"));
        Assert.Equal(secondVisitor, await From("198.51.100.2"));
    }

    [Fact]
    public async Task Publishes_an_openapi_document()
    {
        var document = await Get("/openapi/v1.json");

        Assert.True(document.GetProperty("paths").TryGetProperty("/api/contracts", out _));
    }
}
