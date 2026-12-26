using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Radar.Ingestion;
using Radar.Ingestion.Source;
using Radar.Ingestion.Storage;
using Radar.Search;
using Testcontainers.PostgreSql;

namespace Radar.Api.Tests.Support;

/// <summary>
/// One PostgreSQL and one Elasticsearch container for the test run. Each test class gets its own
/// database and its own index alias, so classes don't see each other's data.
/// </summary>
public sealed class SearchFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18-alpine").Build();

    // Plain HTTP with security off, as in docker-compose.yml: the tests never handle certificates.
    private readonly IContainer elasticsearch = new ContainerBuilder("elasticsearch:9.6.0")
        .WithEnvironment("discovery.type", "single-node")
        .WithEnvironment("xpack.security.enabled", "false")
        .WithEnvironment("ingest.geoip.downloader.enabled", "false")
        .WithEnvironment("ES_JAVA_OPTS", "-Xms512m -Xmx512m")
        .WithPortBinding(9200, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(9200).ForPath("/_cluster/health?wait_for_status=yellow")))
        .Build();

    private readonly SemaphoreSlim apiLock = new(1, 1);
    private ApiFixture? api;

    public Uri ElasticsearchUrl => new($"http://{elasticsearch.Hostname}:{elasticsearch.GetMappedPublicPort(9200)}");

    public Task InitializeAsync() => Task.WhenAll(postgres.StartAsync(), elasticsearch.StartAsync());

    public async Task DisposeAsync()
    {
        if (api is not null)
        {
            await api.DisposeAsync();
        }

        await postgres.DisposeAsync();
        await elasticsearch.DisposeAsync();
    }

    /// <summary>The API over the shared sample contracts, built the first time a test asks for it.</summary>
    public async Task<ApiFixture> ApiAsync()
    {
        await apiLock.WaitAsync();
        try
        {
            if (api is null)
            {
                var created = new ApiFixture(this);
                await created.InitializeAsync();
                api = created;
            }

            return api;
        }
        finally
        {
            apiLock.Release();
        }
    }

    public async Task<string> NewDatabaseAsync()
    {
        var name = $"t_{Guid.NewGuid():N}";
        await using (var admin = NpgsqlDataSource.Create(postgres.GetConnectionString()))
        await using (var create = admin.CreateCommand($"CREATE DATABASE {name}"))
        {
            await create.ExecuteNonQueryAsync();
        }

        var connectionString = new NpgsqlConnectionStringBuilder(postgres.GetConnectionString()) { Database = name }.ConnectionString;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await new SchemaMigrator(dataSource, NullLogger<SchemaMigrator>.Instance).MigrateAsync(CancellationToken.None);
        return connectionString;
    }

    public ContractIndexer Indexer(NpgsqlDataSource dataSource, string alias, out ElasticsearchClient client)
    {
        var options = new SearchOptions { ElasticsearchUrl = ElasticsearchUrl, Alias = alias, BatchSize = 2, ParallelRequests = 2 };
        client = new ElasticsearchClient(new HttpClient { BaseAddress = ElasticsearchUrl });
        return new ContractIndexer(dataSource, client, options, NullLogger<ContractIndexer>.Instance);
    }

    /// <summary>Loads yearly files through the real ingestion, from local ZIPs only.</summary>
    public static async Task<RunSummary> IngestAsync(NpgsqlDataSource dataSource, params LocalSourceFile[] files)
    {
        using var http = new HttpClient(new NoNetwork());
        var runner = new IngestionRunner(
            dataSource, new DatasetCatalog(http), new FileDownloader(http),
            new IngestionOptions { DownloadDirectory = Path.GetTempPath() }, NullLogger<IngestionRunner>.Instance);
        var summary = await runner.RunAsync(new IngestionRequest { Trigger = "test", LocalFiles = files }, CancellationToken.None);
        Assert.Equal("succeeded", summary.Status);
        return summary;
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Tests must not reach the network.");
    }
}

[CollectionDefinition(Name)]
public sealed class SearchCollection : ICollectionFixture<SearchFixture>
{
    public const string Name = "search";
}
