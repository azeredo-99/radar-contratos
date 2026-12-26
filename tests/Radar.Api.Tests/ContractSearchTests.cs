using System.Net;
using System.Text.Json;
using Radar.Api.Tests.Support;
using static Radar.Api.Tests.Support.ApiFixture;

namespace Radar.Api.Tests;

/// <summary>GET /api/contracts against a real Elasticsearch index built from the sample contracts.</summary>
[Collection(SearchCollection.Name)]
public sealed class ContractSearchTests(SearchFixture search) : IAsyncLifetime
{
    private HttpClient client = null!;

    public async Task InitializeAsync() => client = (await search.ApiAsync()).Client;

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<JsonElement> Search(string query)
    {
        var response = await client.GetAsync($"/api/contracts?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    private static long[] Ids(JsonElement result) =>
        [.. result.GetProperty("hits").EnumerateArray().Select(h => h.GetProperty("id").GetInt64())];

    [Fact]
    public async Task Without_a_query_lists_every_indexed_contract_newest_first()
    {
        var result = await Search("");

        Assert.Equal(4, result.GetProperty("total").GetInt64());
        Assert.Equal(2, Ids(result)[^1]); // the only contract signed in 2025
        Assert.Equal(264_700m, result.GetProperty("totalValue").GetDecimal());
    }

    [Theory]
    [InlineData("estradas", 2)]
    [InlineData("ESTRADA", 2)]               // case and plural
    [InlineData("informatico", 1)]           // no accent in the query, accent in the text
    [InlineData("instalacoes", 4)]           // the same, on a plural the stemmer changes
    [InlineData("instalação", 4)]            // singular with accents, plural in the text
    [InlineData("instalacao", 4)]            // singular without accents, plural with them
    [InlineData("juridica consultoria", 3)]  // word order does not matter
    [InlineData("Construções Exemplo", 2)]   // the awardee's name
    public async Task Finds_contracts_by_words_in_the_object_or_a_party(string text, long expected)
    {
        var result = await Search($"q={Uri.EscapeDataString(text)}");

        Assert.Equal(new[] { expected }, Ids(result));
    }

    [Fact]
    public async Task Every_word_must_match()
    {
        var result = await Search("q=estradas+limpeza");

        Assert.Empty(Ids(result));
    }

    [Fact]
    public async Task Highlights_the_matching_words()
    {
        var hit = (await Search("q=estradas")).GetProperty("hits")[0];

        Assert.Contains("<mark>estradas</mark>", hit.GetProperty("highlights")[0].GetString());
    }

    // CA-06: a person's name never finds anything, whether they had a tax number or not.
    [Theory]
    [InlineData(IndividualName)]
    [InlineData("Maria")]
    [InlineData(NoNifName)]
    public async Task Individuals_are_not_searchable_by_name(string name)
    {
        var result = await Search($"q={Uri.EscapeDataString(name)}");

        Assert.Equal(0, result.GetProperty("total").GetInt64());
    }

    [Fact]
    public async Task Results_do_not_show_individuals_as_awardees()
    {
        var hit = (await Search("q=consultoria")).GetProperty("hits")[0];

        Assert.Empty(hit.GetProperty("awardees").EnumerateArray());
        Assert.Single(hit.GetProperty("authorities").EnumerateArray());
    }

    [Theory]
    [InlineData("cpv=45", 2)]
    [InlineData("cpv=45233140-2", 2)]
    [InlineData("district=Porto", 2)]
    [InlineData("municipality=Barcelos&q=informatico", 1)]
    [InlineData("procedure=Concurso%20p%C3%BAblico", 2)]
    [InlineData("minPrice=100000", 2)]
    [InlineData("maxPrice=1200", 4)]
    [InlineData("from=2025-01-01&to=2025-12-31", 2)]
    public async Task Filters_narrow_the_results(string filter, long expected)
    {
        var result = await Search(filter);

        Assert.Equal(new[] { expected }, Ids(result));
    }

    [Fact]
    public async Task Filters_by_the_entity_on_either_side()
    {
        var entity = await FirstEntityId("Construções");

        Assert.Equal(new long[] { 2 }, Ids(await Search($"awardee={entity}")));
        Assert.Empty(Ids(await Search($"authority={entity}")));
    }

    [Fact]
    public async Task Sorts_by_price()
    {
        Assert.Equal(new long[] { 2, 1, 3, 4 }, Ids(await Search("sort=priceHigh")));
        Assert.Equal(new long[] { 4, 3, 1, 2 }, Ids(await Search("sort=PRICELOW")));
    }

    [Fact]
    public async Task Pages_through_the_results()
    {
        var first = await Search("sort=priceHigh&pageSize=3");
        var second = await Search("sort=priceHigh&pageSize=3&page=2");

        Assert.Equal(new long[] { 2, 1, 3 }, Ids(first));
        Assert.Equal(new long[] { 4 }, Ids(second));
        Assert.Equal(4, second.GetProperty("total").GetInt64());
    }

    [Fact]
    public async Task Counts_the_results_by_procedure_district_cpv_and_year()
    {
        var facets = (await Search("")).GetProperty("facets");

        Assert.Equal("Ajuste Direto Regime Geral:3,Concurso público:1", Facet(facets, "procedureType"));
        Assert.Equal("Braga:3,Porto:1", Facet(facets, "district"));
        Assert.Equal("72:3,45:1", Facet(facets, "cpvDivision"));
        Assert.Equal("2026:3,2025:1", Facet(facets, "year"));
    }

    [Theory]
    [InlineData("pageSize=51", "pageSize")]
    [InlineData("pageSize=0", "pageSize")]
    [InlineData("page=0", "page")]
    [InlineData("page=201&pageSize=50", "page")]
    [InlineData("minPrice=10&maxPrice=5", "minPrice")]
    [InlineData("from=2026-02-01&to=2026-01-01", "signedFrom")]
    [InlineData("cpv=abc", "cpv")]
    [InlineData("sort=cheapest", "sort")]
    [InlineData("sort=3", "sort")]
    public async Task Rejects_invalid_queries_with_the_field_at_fault(string query, string field)
    {
        var response = await client.GetAsync($"/api/contracts?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _));
    }

    private async Task<long> FirstEntityId(string name)
    {
        var entities = JsonDocument.Parse(await client.GetStringAsync($"/api/entities?q={Uri.EscapeDataString(name)}")).RootElement;
        return entities[0].GetProperty("id").GetInt64();
    }

    private static string Facet(JsonElement facets, string name) => string.Join(",",
        facets.GetProperty(name).EnumerateArray().Select(v => $"{v.GetProperty("value").GetString()}:{v.GetProperty("count").GetInt64()}"));
}
