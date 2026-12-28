using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Radar.Ingestion.Parsing;

public sealed record ParseOutcome(ContractRecord? Contract, string? RejectReason)
{
    public static ParseOutcome Accept(ContractRecord contract) => new(contract, null);

    public static ParseOutcome Reject(string reason) => new(null, reason);
}

/// <summary>
/// Maps one element of a Portal BASE yearly file to a <see cref="ContractRecord"/>.
/// Field names are the publisher's. Nothing is dropped: the raw JSON is kept as received,
/// and values that cannot be read become data-quality problems instead of errors.
/// </summary>
public static class ContractParser
{
    /// <summary>
    /// Raise this when the parser reads the same JSON differently, so stored contracts are re-read
    /// (migration 0007). 2: free text cleaned by <see cref="TextCleaner"/>. 3: text encoded twice is
    /// decoded twice.
    /// </summary>
    public const short Version = 3;

    public const string RejectNotAnObject = "not_an_object";
    public const string RejectMissingId = "missing_id";

    private static readonly string[] DateFormats = ["yyyy-MM-dd", "dd-MM-yyyy", "dd/MM/yyyy"];

    public static ParseOutcome Parse(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return ParseOutcome.Reject(RejectNotAnObject);
        }

        var id = Long(element, "idcontrato");
        if (id is null)
        {
            return ParseOutcome.Reject(RejectMissingId);
        }

        var problems = new List<string>();
        var raw = element.GetRawText();
        var parties = Parties(element, problems);
        var (cpvCodes, mainCpv) = Cpv(element, problems);
        var price = Decimal(element, "precoContratual", problems);

        if (price is null)
        {
            problems.Add(Problem.PriceMissing);
        }
        else if (price == 0)
        {
            problems.Add(Problem.PriceZero);
        }
        else if (price < 0)
        {
            problems.Add(Problem.PriceNegative);
        }

        var contract = new ContractRecord
        {
            Id = id.Value,
            Year = (int?)Long(element, "Ano"),
            ProcedureId = Long(element, "idprocedimento"),
            ProcedureType = Line(Text(element, "tipoprocedimento"), problems),
            Object = Line(Text(element, "objectoContrato"), problems),
            Description = Block(Text(element, "descContrato"), problems),
            ContractTypes = TextList(element, "tipoContrato", problems),
            PublishedOn = Date(element, "dataPublicacao", problems),
            SignedOn = Date(element, "dataCelebracaoContrato", problems),
            AwardDecidedOn = Date(element, "dataDecisaoAdjudicacao", problems),
            ClosedOn = Date(element, "dataFechoContrato", problems),
            Price = price,
            BasePrice = Decimal(element, "precoBaseProcedimento", problems),
            EffectivePrice = Decimal(element, "PrecoTotalEfetivo", problems),
            ExecutionDays = (int?)Long(element, "prazoExecucao"),
            MainCpv = mainCpv,
            CpvCodes = cpvCodes,
            Places = TextList(element, "localExecucao", problems),
            Regime = Line(Text(element, "regime"), problems),
            LegalBasis = Line(Text(element, "fundamentacao"), problems),
            Centralised = YesNo(Text(element, "ProcedimentoCentralizado")),
            Status = Line(Text(element, "estadoContrato"), problems),
            Parties = parties,
            Problems = [.. problems.Distinct()],
            RawJson = raw,
            RawHash = SHA256.HashData(Encoding.UTF8.GetBytes(raw)),
        };

        return ParseOutcome.Accept(contract);
    }

    private static List<PartyRecord> Parties(JsonElement element, List<string> problems)
    {
        var parties = new List<PartyRecord>();
        AddParties(element, "adjudicante", PartyRole.Authority, parties, problems);
        AddParties(element, "adjudicatarios", PartyRole.Awardee, parties, problems);

        if (!parties.Exists(p => p.Role == PartyRole.Authority))
        {
            problems.Add(Problem.NoAuthority);
        }

        if (!parties.Exists(p => p.Role == PartyRole.Awardee))
        {
            problems.Add(Problem.NoAwardee);
        }

        return parties;
    }

    private static void AddParties(
        JsonElement element, string field, PartyRole role, List<PartyRecord> parties, List<string> problems)
    {
        if (!element.TryGetProperty(field, out var list) || list.ValueKind == JsonValueKind.Null)
        {
            return;
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            problems.Add(Problem.UnexpectedShapeOf(field));
            return;
        }

        var position = 0;
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                problems.Add(Problem.UnexpectedShapeOf(field));
                continue;
            }

            var country = Text(item, "codPaisEntContrato");
            var (nif, status) = Nif.Classify(Text(item, "nifEntContrato"), country);
            var isIndividual = role == PartyRole.Awardee && status switch
            {
                NifStatus.Valid => Nif.BelongsToIndividual(nif!),
                NifStatus.Foreign => false,
                _ => true,
            };

            switch (role, status)
            {
                case (PartyRole.Authority, NifStatus.Invalid or NifStatus.Missing):
                    problems.Add(Problem.AuthorityInvalidNif);
                    break;
                case (PartyRole.Awardee, NifStatus.Missing):
                    problems.Add(Problem.AwardeeMissingNif);
                    break;
                case (PartyRole.Awardee, NifStatus.Invalid):
                    problems.Add(Problem.AwardeeInvalidNif);
                    break;
            }

            parties.Add(new PartyRecord(role, position++, nif, status, country, Line(Text(item, "descEntContrato"), problems), isIndividual));
        }
    }

    private static (string[] Codes, string? Main) Cpv(JsonElement element, List<string> problems)
    {
        if (!element.TryGetProperty("CPV", out var list) || list.ValueKind == JsonValueKind.Null)
        {
            return ([], null);
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            problems.Add(Problem.UnexpectedShapeOf("CPV"));
            return ([], null);
        }

        var codes = new List<string>();
        string? main = null;
        foreach (var item in list.EnumerateArray())
        {
            var code = item.ValueKind == JsonValueKind.Object ? Text(item, "cpvID") : null;
            if (code is null)
            {
                problems.Add(Problem.UnexpectedShapeOf("CPV"));
                continue;
            }

            codes.Add(code);
            if (main is null && Text(item, "CPVObjeto") == "Principal")
            {
                main = code;
            }
        }

        return ([.. codes], main ?? codes.FirstOrDefault());
    }

    private static string? Line(string? value, List<string> problems) => Record(TextCleaner.Line(value), problems);

    private static string? Block(string? value, List<string> problems) => Record(TextCleaner.Block(value), problems);

    /// <summary>Keeps the cleaned text and notes, as a data-quality problem, a repair or a lost character.</summary>
    private static string? Record((string? Text, TextIssues Issues) cleaned, List<string> problems)
    {
        if (cleaned.Issues.HasFlag(TextIssues.Repaired))
        {
            problems.Add(Problem.TextRepaired);
        }

        if (cleaned.Issues.HasFlag(TextIssues.Lost))
        {
            problems.Add(Problem.TextLost);
        }

        return cleaned.Text;
    }

    private static string? Text(JsonElement element, string field)
    {
        if (!element.TryGetProperty(field, out var value))
        {
            return null;
        }

        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };

        text = text?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static string[] TextList(JsonElement element, string field, List<string> problems)
    {
        if (!element.TryGetProperty(field, out var value))
        {
            return [];
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
                return [];
            case JsonValueKind.String:
                return Line(Text(element, field), problems) is { } single ? [single] : [];
            case JsonValueKind.Array:
                var items = new List<string>();
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && Line(item.GetString(), problems) is { } text)
                    {
                        items.Add(text);
                    }
                }

                return [.. items];
            default:
                problems.Add(Problem.UnexpectedShapeOf(field));
                return [];
        }
    }

    private static long? Long(JsonElement element, string field)
    {
        if (!element.TryGetProperty(field, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var n) => n,
            JsonValueKind.String when long.TryParse(value.GetString()?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) => n,
            _ => null,
        };
    }

    private static decimal? Decimal(JsonElement element, string field, List<string> problems)
    {
        if (!element.TryGetProperty(field, out var value))
        {
            return null;
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
                return null;
            case JsonValueKind.Number when value.TryGetDecimal(out var number):
                return number;
            case JsonValueKind.String when string.IsNullOrWhiteSpace(value.GetString()):
                return null;
            case JsonValueKind.String when decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var number):
                return number;
            default:
                problems.Add(Problem.UnexpectedShapeOf(field));
                return null;
        }
    }

    private static DateOnly? Date(JsonElement element, string field, List<string> problems)
    {
        var text = Text(element, field);
        if (text is null)
        {
            return null;
        }

        if (DateOnly.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        problems.Add(Problem.InvalidDate(field));
        return null;
    }

    private static bool? YesNo(string? text) => text switch
    {
        "Sim" => true,
        "Não" => false,
        _ => null,
    };
}
