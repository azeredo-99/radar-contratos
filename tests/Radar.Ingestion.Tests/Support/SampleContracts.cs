using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace Radar.Ingestion.Tests.Support;

/// <summary>
/// Contracts shaped like the Portal BASE records measured in docs/data-profile.md.
/// Names and NIFs are made up; the NIFs have valid check digits.
/// </summary>
internal static class SampleContracts
{
    public const string AuthorityNif = "600000010";
    public const string CompanyNif = "500000026";
    public const string OtherCompanyNif = "510000037";
    public const string IndividualNif = "234567899";

    public static JsonObject Contract(long id, decimal price = 9000m) => new()
    {
        ["idcontrato"] = id.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["nAnuncio"] = "",
        ["TipoAnuncio"] = "",
        ["tipoContrato"] = new JsonArray("Aquisição de serviços"),
        ["idprocedimento"] = (id * 10).ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["tipoprocedimento"] = "Ajuste Direto Regime Geral",
        ["objectoContrato"] = "Manutenção de equipamento informático",
        ["descContrato"] = "Contrato de manutenção",
        ["adjudicante"] = new JsonArray(Party(AuthorityNif, "Câmara Municipal de Exemplo")),
        ["adjudicatarios"] = new JsonArray(Party(CompanyNif, "Exemplo Informática, Lda.")),
        ["dataPublicacao"] = "2026-03-02",
        ["dataCelebracaoContrato"] = "2026-02-23",
        ["precoContratual"] = price,
        ["CPV"] = new JsonArray(
            new JsonObject { ["cpvID"] = "50312000-5", ["cpvdescricao"] = "Manutenção de equipamento informático", ["cpvValor"] = 1000.0, ["CPVObjeto"] = "Secundário" },
            new JsonObject { ["cpvID"] = "72210000-0", ["cpvdescricao"] = "Serviços de programação", ["cpvValor"] = 8000.0, ["CPVObjeto"] = "Principal" }),
        ["prazoExecucao"] = 81,
        ["localExecucao"] = new JsonArray("Portugal, Braga, Barcelos"),
        ["fundamentacao"] = "Artigo 20.º, n.º 1, alínea d) do Código dos Contratos Públicos",
        ["ProcedimentoCentralizado"] = "Não",
        ["precoBaseProcedimento"] = 10000.0,
        ["dataDecisaoAdjudicacao"] = "2026-02-10",
        ["dataFechoContrato"] = "",
        ["PrecoTotalEfetivo"] = 0.0,
        ["regime"] = "Código dos Contratos Públicos (DL 111-B/2017)",
        ["concorrentes"] = null,
        ["Ano"] = 2026,
        ["estadoContrato"] = "",
        ["ocorrencias"] = false,
    };

    public static JsonObject Party(string nif, string name, string country = "PRT") => new()
    {
        ["nifEntContrato"] = nif,
        ["descEntContrato"] = name,
        ["codPaisEntContrato"] = country,
        ["NUTsCod"] = "PT112",
        ["NUTsDesc"] = "Cávado",
    };

    public static JsonObject With(this JsonObject contract, string field, JsonNode? value)
    {
        var copy = (JsonObject)contract.DeepClone();
        copy[field] = value;
        return copy;
    }

    /// <summary>Writes a yearly ZIP with one JSON array, like the publisher's files.</summary>
    public static string Zip(string directory, int year, params JsonNode[] contracts) =>
        ZipRaw(directory, year, new JsonArray([.. contracts.Select(c => c.DeepClone())]).ToJsonString());

    public static string ZipRaw(string directory, int year, string json, string? fileName = null)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName ?? $"contratos{year}-{Guid.NewGuid():N}.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = zip.CreateEntry($"Contratos{year}.json");
        using var stream = entry.Open();
        stream.Write(Encoding.UTF8.GetBytes(json));
        return path;
    }

    public static async IAsyncEnumerable<System.Text.Json.JsonElement> Elements(params JsonNode[] contracts)
    {
        foreach (var contract in contracts)
        {
            await Task.Yield();
            yield return System.Text.Json.JsonSerializer.SerializeToElement(contract);
        }
    }
}
