using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Radar.Ingestion.Storage;
using Testcontainers.PostgreSql;

namespace Radar.Ingestion.Tests.Support;

/// <summary>One PostgreSQL container for the test run; each test gets its own empty database.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder("postgres:18-alpine").Build();

    public Task InitializeAsync() => container.StartAsync();

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    public async Task<NpgsqlDataSource> NewDatabaseAsync()
    {
        var name = $"t_{Guid.NewGuid():N}";
        await using (var admin = NpgsqlDataSource.Create(container.GetConnectionString()))
        await using (var create = admin.CreateCommand($"CREATE DATABASE {name}"))
        {
            await create.ExecuteNonQueryAsync();
        }

        var builder = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = name };
        var dataSource = NpgsqlDataSource.Create(builder.ConnectionString);
        await new SchemaMigrator(dataSource, NullLogger<SchemaMigrator>.Instance).MigrateAsync(CancellationToken.None);
        return dataSource;
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
