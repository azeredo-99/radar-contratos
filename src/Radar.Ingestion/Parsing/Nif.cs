namespace Radar.Ingestion.Parsing;

public enum NifStatus
{
    Valid,
    Invalid,
    Missing,
    Foreign,
}

/// <summary>Portuguese tax numbers (NIF), as they appear in the Portal BASE files.</summary>
public static class Nif
{
    public const string Portugal = "PRT";

    /// <summary>Nine digits whose last digit matches the mod-11 check digit.</summary>
    public static bool HasValidCheckDigit(ReadOnlySpan<char> nif)
    {
        if (nif.Length != 9)
        {
            return false;
        }

        foreach (var c in nif)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        var sum = 0;
        for (var i = 0; i < 8; i++)
        {
            sum += (nif[i] - '0') * (9 - i);
        }

        var check = 11 - sum % 11;
        if (check >= 10)
        {
            check = 0;
        }

        return check == nif[8] - '0';
    }

    /// <summary>NIFs starting with 1, 2, 3 or 45 are issued to natural persons.</summary>
    public static bool BelongsToIndividual(string validNif) =>
        validNif[0] is '1' or '2' or '3' || validNif.StartsWith("45", StringComparison.Ordinal);

    /// <summary>
    /// Classifies an identifier. «-» and empty values are missing. An identifier with a country
    /// other than Portugal is kept as published, because foreign identifiers have no common rule.
    /// </summary>
    public static (string? Value, NifStatus Status) Classify(string? raw, string? country)
    {
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value) || value.AsSpan().Trim('-').IsEmpty)
        {
            return (null, NifStatus.Missing);
        }

        if (!string.IsNullOrEmpty(country) && country != Portugal)
        {
            return (value, NifStatus.Foreign);
        }

        return HasValidCheckDigit(value) ? (value, NifStatus.Valid) : (value, NifStatus.Invalid);
    }
}
