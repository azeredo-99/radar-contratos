using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Radar.Api.Data;

/// <summary>
/// Read-only view of the tables the worker writes (ADR-0001, ADR-0005). The schema is owned by
/// the SQL migrations in Radar.Ingestion; this context never creates or changes it.
/// </summary>
public sealed class RadarDb(DbContextOptions<RadarDb> options) : DbContext(options)
{
    public DbSet<Contract> Contracts => Set<Contract>();
    public DbSet<ContractParty> ContractParties => Set<ContractParty>();
    public DbSet<ContractChange> ContractChanges => Set<ContractChange>();
    public DbSet<Entity> Entities => Set<Entity>();
    public DbSet<EntityName> EntityNames => Set<EntityName>();
    public DbSet<IngestionRun> IngestionRuns => Set<IngestionRun>();
    public DbSet<SourceFile> SourceFiles => Set<SourceFile>();
    public DbSet<IngestionRunFile> IngestionRunFiles => Set<IngestionRunFile>();
    public DbSet<SearchIndexState> SearchIndexState => Set<SearchIndexState>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Contract>().ToTable("contracts").Property(c => c.Raw).HasColumnType("jsonb");
        model.Entity<ContractParty>().ToTable("contract_parties").HasKey(p => new { p.ContractId, p.Role, p.Position });
        model.Entity<ContractChange>().ToTable("contract_changes");
        model.Entity<ContractChange>().Property(c => c.OldValue).HasColumnType("jsonb");
        model.Entity<ContractChange>().Property(c => c.NewValue).HasColumnType("jsonb");
        model.Entity<Entity>().ToTable("entities");
        model.Entity<EntityName>().ToTable("entity_names").HasKey(n => new { n.EntityId, n.Name });
        model.Entity<IngestionRun>().ToTable("ingestion_runs");
        model.Entity<SourceFile>().ToTable("source_files").HasKey(f => f.Year);
        model.Entity<IngestionRunFile>().ToTable("ingestion_run_files").HasKey(f => new { f.RunId, f.Year });
        model.Entity<IngestionRunFile>().Property(f => f.Problems).HasColumnType("jsonb");
        model.Entity<IngestionRunFile>().Property(f => f.Rejections).HasColumnType("jsonb");
        model.Entity<SearchIndexState>().ToTable("search_index_state").HasKey(s => s.Alias);

        foreach (var property in model.Model.GetEntityTypes().SelectMany(t => t.GetProperties()))
        {
            property.SetColumnName(SnakeCase(property.Name));
        }
    }

    internal static string SnakeCase(string name)
    {
        var result = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0)
            {
                result.Append('_');
            }

            result.Append(char.ToLowerInvariant(name[i]));
        }

        return result.ToString();
    }
}

public sealed class Contract
{
    public long Id { get; set; }
    public int SourceYear { get; set; }
    public int? Year { get; set; }
    public long? ProcedureId { get; set; }
    public string? ProcedureType { get; set; }
    public string? Object { get; set; }
    public string? Description { get; set; }
    public string[] ContractTypes { get; set; } = [];
    public DateOnly? PublishedOn { get; set; }
    public DateOnly? SignedOn { get; set; }
    public DateOnly? AwardDecidedOn { get; set; }
    public DateOnly? ClosedOn { get; set; }
    public decimal? Price { get; set; }
    public decimal? BasePrice { get; set; }
    public decimal? EffectivePrice { get; set; }
    public int? ExecutionDays { get; set; }
    public string? MainCpv { get; set; }
    public string[] CpvCodes { get; set; } = [];
    public string[] Places { get; set; } = [];
    public string? Regime { get; set; }
    public string? LegalBasis { get; set; }
    public bool? Centralised { get; set; }
    public string? Status { get; set; }
    public string[] Problems { get; set; } = [];
    public string Raw { get; set; } = "{}";
    public long FirstSeenRunId { get; set; }
    public long ChangedRunId { get; set; }
    public long? MissingSinceRunId { get; set; }
}

public sealed class ContractParty
{
    public long ContractId { get; set; }
    public string Role { get; set; } = "";
    public short Position { get; set; }
    public string? Nif { get; set; }
    public string NifStatus { get; set; } = "";
    public string? Country { get; set; }
    public string? Name { get; set; }
    public bool IsIndividual { get; set; }
    public long? EntityId { get; set; }
}

public sealed class ContractChange
{
    public long Id { get; set; }
    public long ContractId { get; set; }
    public long RunId { get; set; }
    public string Field { get; set; } = "";
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
}

public sealed class Entity
{
    public long Id { get; set; }
    public string Country { get; set; } = "";
    public string Identifier { get; set; } = "";
    public string? DisplayName { get; set; }
    public int NameCount { get; set; }
    public int AuthorityContracts { get; set; }
    public decimal AuthorityValue { get; set; }
    public int AwardeeContracts { get; set; }
    public decimal AwardeeValue { get; set; }
    public DateOnly? FirstSignedOn { get; set; }
    public DateOnly? LastSignedOn { get; set; }
}

public sealed class EntityName
{
    public long EntityId { get; set; }
    public string Name { get; set; } = "";
    public int ContractCount { get; set; }
    public int RecentCount { get; set; }
    public DateOnly? FirstSignedOn { get; set; }
    public DateOnly? LastSignedOn { get; set; }
}

public sealed class IngestionRun
{
    public long Id { get; set; }
    public string Trigger { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string Status { get; set; } = "";
    public string? Error { get; set; }
    public long? EntitiesDurationMs { get; set; }
}

public sealed class SourceFile
{
    public int Year { get; set; }
    public string ResourceId { get; set; } = "";
    public string Url { get; set; } = "";
    public string Sha1 { get; set; } = "";
    public long? SizeBytes { get; set; }
    public DateTimeOffset? SourceModifiedAt { get; set; }
    public long LoadedRunId { get; set; }
    public DateTimeOffset LoadedAt { get; set; }
    public int ContractCount { get; set; }
}

public sealed class IngestionRunFile
{
    public long RunId { get; set; }
    public int Year { get; set; }
    public string Sha1 { get; set; } = "";
    public string Status { get; set; } = "";
    public int ReadCount { get; set; }
    public int Rejected { get; set; }
    public int Inserted { get; set; }
    public int Updated { get; set; }
    public int Unchanged { get; set; }
    public int Missing { get; set; }
    public int Reappeared { get; set; }
    public int FieldChanges { get; set; }
    public string Problems { get; set; } = "{}";
    public string Rejections { get; set; } = "{}";
    public long DurationMs { get; set; }
    public string? Error { get; set; }
}

public sealed class SearchIndexState
{
    public string Alias { get; set; } = "";
    public string IndexName { get; set; } = "";
    public long IndexedRunId { get; set; }
    public DateTimeOffset IndexedAt { get; set; }
    public long DocumentCount { get; set; }
}
