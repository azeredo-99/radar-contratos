namespace Radar.Ingestion.Parsing;

public enum PartyRole
{
    Authority,
    Awardee,
}

/// <param name="IsIndividual">
/// True for awardees that are, or may be, natural persons: a NIF of an individual, or no valid NIF
/// at all. These never get an entity page or appear in search (ADR-0004).
/// </param>
public sealed record PartyRecord(
    PartyRole Role,
    int Position,
    string? Nif,
    NifStatus NifStatus,
    string? Country,
    string? Name,
    bool IsIndividual);

/// <summary>One contract, with cleaned fields next to the raw JSON as received.</summary>
public sealed class ContractRecord
{
    public required long Id { get; init; }
    public int? Year { get; init; }
    public long? ProcedureId { get; init; }
    public string? ProcedureType { get; init; }
    public string? Object { get; init; }
    public string? Description { get; init; }
    public required string[] ContractTypes { get; init; }
    public DateOnly? PublishedOn { get; init; }
    public DateOnly? SignedOn { get; init; }
    public DateOnly? AwardDecidedOn { get; init; }
    public DateOnly? ClosedOn { get; init; }
    public decimal? Price { get; init; }
    public decimal? BasePrice { get; init; }
    public decimal? EffectivePrice { get; init; }
    public int? ExecutionDays { get; init; }
    public string? MainCpv { get; init; }
    public required string[] CpvCodes { get; init; }
    public required string[] Places { get; init; }
    public string? Regime { get; init; }
    public string? LegalBasis { get; init; }
    public bool? Centralised { get; init; }
    public string? Status { get; init; }
    public required IReadOnlyList<PartyRecord> Parties { get; init; }

    /// <summary>Data-quality codes found while parsing, see <see cref="Problem"/>.</summary>
    public required string[] Problems { get; init; }

    public required string RawJson { get; init; }

    /// <summary>SHA-256 of the raw JSON text, used to skip unchanged contracts cheaply.</summary>
    public required byte[] RawHash { get; init; }
}

/// <summary>Data-quality codes. They are counted per file and stored per contract.</summary>
public static class Problem
{
    public const string PriceMissing = "price_missing";
    public const string PriceZero = "price_zero";
    public const string PriceNegative = "price_negative";
    public const string NoAuthority = "no_authority";
    public const string NoAwardee = "no_awardee";
    public const string AuthorityInvalidNif = "authority_invalid_nif";
    public const string AwardeeMissingNif = "awardee_missing_nif";
    public const string AwardeeInvalidNif = "awardee_invalid_nif";
    public const string UnexpectedShape = "unexpected_shape";
    public const string TextRepaired = "text_repaired";
    public const string TextLost = "text_lost";

    public static string InvalidDate(string field) => $"invalid_date:{field}";

    public static string UnexpectedShapeOf(string field) => $"{UnexpectedShape}:{field}";
}
