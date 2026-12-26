using System.Globalization;
using System.Text;

namespace Radar.Search;

/// <summary>
/// Reads a contract search from URL parameters. The API, the web app and saved alerts use the same
/// names, so a saved alert is just the query string of a search.
/// </summary>
public static class ContractQueryParser
{
    /// <summary>The parameters a search understands, in the order a normalised query string lists them.</summary>
    public static readonly string[] Names =
        ["q", "cpv", "district", "municipality", "procedure", "minPrice", "maxPrice", "from", "to", "authority", "awardee", "signal", "sort", "page", "pageSize"];

    /// <summary>The parameters that choose which contracts match, as opposed to how they are shown.</summary>
    public static readonly string[] FilterNames =
        ["q", "cpv", "district", "municipality", "procedure", "minPrice", "maxPrice", "from", "to", "authority", "awardee", "signal"];

    public static (ContractQuery Query, Dictionary<string, string[]> Errors) Parse(IEnumerable<KeyValuePair<string, string?>> parameters)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in parameters)
        {
            if (!string.IsNullOrWhiteSpace(value) && Names.Contains(name))
            {
                values.TryAdd(name, value.Trim());
            }
        }

        var errors = new Dictionary<string, string[]>();
        string? Text(string name) => values.GetValueOrDefault(name);

        T? Number<T>(string name, string message) where T : struct, IParsable<T>
        {
            if (Text(name) is not { } text) return null;
            if (T.TryParse(text, CultureInfo.InvariantCulture, out var number)) return number;
            errors[name] = [message];
            return null;
        }

        DateOnly? Date(string name)
        {
            if (Text(name) is not { } text) return null;
            if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date;
            errors[name] = ["Dates are written yyyy-MM-dd."];
            return null;
        }

        ContractSort? sort = null;
        if (Text("sort") is { } sortText)
        {
            if (!int.TryParse(sortText, out _) && Enum.TryParse<ContractSort>(sortText, ignoreCase: true, out var parsed))
            {
                sort = parsed;
            }
            else
            {
                errors["sort"] = ["Sort by relevance, newest, oldest, priceHigh or priceLow."];
            }
        }

        var query = new ContractQuery
        {
            Text = Text("q"),
            Cpv = Text("cpv"),
            District = Text("district"),
            Municipality = Text("municipality"),
            ProcedureType = Text("procedure"),
            MinPrice = Number<decimal>("minPrice", "The minimum price is a number."),
            MaxPrice = Number<decimal>("maxPrice", "The maximum price is a number."),
            SignedFrom = Date("from"),
            SignedTo = Date("to"),
            AuthorityId = Number<long>("authority", "The authority is an entity id."),
            AwardeeId = Number<long>("awardee", "The awardee is an entity id."),
            Signal = Text("signal"),
            Sort = sort,
            Page = Number<int>("page", "The page is a whole number.") ?? 1,
            PageSize = Number<int>("pageSize", "The page size is a whole number.") ?? 20,
        };

        foreach (var (field, message) in query.Validate())
        {
            errors.TryAdd(field, [message]);
        }

        return (query, errors);
    }

    public static (ContractQuery Query, Dictionary<string, string[]> Errors) Parse(string queryString) =>
        Parse(Split(queryString));

    /// <summary>
    /// The filters of a search as a query string with a fixed order, without paging or sorting:
    /// two alerts for the same search have the same text.
    /// </summary>
    public static string Normalise(string queryString)
    {
        var values = Split(queryString).Where(p => !string.IsNullOrWhiteSpace(p.Value))
            .GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.First().Value!.Trim());
        var builder = new StringBuilder();
        foreach (var name in FilterNames)
        {
            if (values.TryGetValue(name, out var value))
            {
                builder.Append(builder.Length == 0 ? "" : "&").Append(name).Append('=').Append(Uri.EscapeDataString(value));
            }
        }

        return builder.ToString();
    }

    private static IEnumerable<KeyValuePair<string, string?>> Split(string queryString)
    {
        foreach (var pair in queryString.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            var name = equals < 0 ? pair : pair[..equals];
            var value = equals < 0 ? "" : pair[(equals + 1)..];
            yield return new(Decode(name), Decode(value));
        }
    }

    private static string Decode(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));
}
