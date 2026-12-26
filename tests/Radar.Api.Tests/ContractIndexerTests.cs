using System.Text.Json.Nodes;
using Npgsql;
using Radar.Api.Tests.Support;
using Radar.Ingestion;
using Radar.Search;
using static Radar.Ingestion.Tests.Support.SampleContracts;

namespace Radar.Api.Tests;

/// <summary>Building the search index and keeping it in step with the database.</summary>
[Collection(SearchCollection.Name)]
public sealed class ContractIndexerTests(SearchFixture search) : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "radar-index-tests", Guid.NewGuid().ToString("N"));
    private readonly string alias = $"test-{Guid.NewGuid():N}";
    private NpgsqlDataSource db = null!;
    private ContractIndexer indexer = null!;
    private ElasticsearchClient elastic = null!;

    public async Task InitializeAsync()
    {
        db = NpgsqlDataSource.Create(await search.NewDatabaseAsync());
        indexer = search.Indexer(db, alias, out elastic);
    }

    public async Task DisposeAsync()
    {
        await db.DisposeAsync();
        if (await elastic.ExistsAsync($"/_alias/{alias}", CancellationToken.None))
        {
            foreach (var index in await AliasTargets())
            {
                await elastic.SendAsync(HttpMethod.Delete, $"/{index}", null, CancellationToken.None);
            }
        }

        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private Task Load(params JsonNode[] contracts) =>
        SearchFixture.IngestAsync(db, new LocalSourceFile(2026, Zip(directory, 2026, contracts)));

    private async Task<string[]> AliasTargets() =>
        [.. (await elastic.SendAsync(HttpMethod.Get, $"/_alias/{alias}", null, CancellationToken.None)).AsObject().Select(p => p.Key)];

    private async Task<JsonNode?> Document(long id)
    {
        var result = await elastic.SendAsync(HttpMethod.Get, $"/{alias}/_search?q=id:{id}", null, CancellationToken.None);
        return result["hits"]!["hits"]!.AsArray().SingleOrDefault()?["_source"];
    }

    [Fact]
    public async Task The_first_indexing_builds_the_index_and_points_the_alias_to_it()
    {
        await Load(Contract(1), Contract(2), Contract(3));

        var result = await indexer.IndexChangesAsync(CancellationToken.None);

        Assert.Equal(("rebuild", 3, 3L), (result.Mode, result.Indexed, result.DocumentCount));
        Assert.Equal(new[] { result.IndexName }, await AliasTargets());
    }

    [Fact]
    public async Task Later_runs_send_only_what_changed()
    {
        await Load(Contract(1), Contract(2), Contract(3));
        await indexer.IndexChangesAsync(CancellationToken.None);

        // Contract 1 changes price, 2 is gone from the file, 3 is the same, 4 is new.
        await Load(Contract(1, 7_000m), Contract(3), Contract(4));
        var result = await indexer.IndexChangesAsync(CancellationToken.None);

        Assert.Equal(("changes", 2, 1, 3L), (result.Mode, result.Indexed, result.Deleted, result.DocumentCount));
        Assert.Equal(7_000m, (await Document(1))!["price"]!.GetValue<decimal>());
        Assert.Null(await Document(2));
        Assert.NotNull(await Document(4));
    }

    [Fact]
    public async Task Nothing_to_send_when_nothing_ran()
    {
        await Load(Contract(1));
        await indexer.IndexChangesAsync(CancellationToken.None);

        var result = await indexer.IndexChangesAsync(CancellationToken.None);

        Assert.Equal(("changes", 0, 0, 1L), (result.Mode, result.Indexed, result.Deleted, result.DocumentCount));
    }

    [Fact]
    public async Task A_contract_that_comes_back_is_indexed_again()
    {
        await Load(Contract(1), Contract(2));
        await indexer.IndexChangesAsync(CancellationToken.None);
        await Load(Contract(1));
        await indexer.IndexChangesAsync(CancellationToken.None);

        await Load(Contract(1), Contract(2));
        var result = await indexer.IndexChangesAsync(CancellationToken.None);

        Assert.Equal((1, 2L), (result.Indexed, result.DocumentCount));
        Assert.NotNull(await Document(2));
    }

    [Fact]
    public async Task A_rebuild_replaces_the_index_and_deletes_the_old_one()
    {
        await Load(Contract(1));
        var first = await indexer.RebuildAsync(CancellationToken.None);

        var second = await indexer.RebuildAsync(CancellationToken.None);

        Assert.NotEqual(first.IndexName, second.IndexName);
        Assert.Equal(new[] { second.IndexName }, await AliasTargets());
        Assert.False(await elastic.ExistsAsync($"/{first.IndexName}", CancellationToken.None));
    }

    [Fact]
    public async Task A_lost_index_is_rebuilt()
    {
        await Load(Contract(1));
        var first = await indexer.IndexChangesAsync(CancellationToken.None);
        await elastic.SendAsync(HttpMethod.Delete, $"/{first.IndexName}", null, CancellationToken.None);

        var result = await indexer.IndexChangesAsync(CancellationToken.None);

        Assert.Equal(("rebuild", 1L), (result.Mode, result.DocumentCount));
    }

    [Fact]
    public async Task Documents_hold_places_cpv_division_and_companies_but_no_individuals()
    {
        await Load(Contract(1)
            .With("adjudicatarios", new JsonArray(Party(CompanyNif, "Exemplo Informática, Lda."), Party(IndividualNif, "Pessoa Singular")))
            .With("localExecucao", new JsonArray("Portugal, Braga, Barcelos", "Portugal, Braga, Braga", "Espanha, Galiza, Vigo")));
        await indexer.IndexChangesAsync(CancellationToken.None);

        var document = (await Document(1))!;

        Assert.Equal("72", document["cpv_division"]!.GetValue<string>());
        Assert.Equal(new[] { "Braga" }, document["districts"]!.AsArray().Select(d => d!.GetValue<string>()));
        Assert.Equal(new[] { "Barcelos", "Braga" }, document["municipalities"]!.AsArray().Select(d => d!.GetValue<string>()));
        Assert.Equal(new[] { "Exemplo Informática, Lda." }, document["awardees"]!.AsArray().Select(a => a!["name"]!.GetValue<string>()));
        Assert.DoesNotContain("Pessoa Singular", document.ToJsonString());
    }
}
