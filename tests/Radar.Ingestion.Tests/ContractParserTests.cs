using System.Text.Json;
using System.Text.Json.Nodes;
using Radar.Ingestion.Parsing;
using static Radar.Ingestion.Tests.Support.SampleContracts;

namespace Radar.Ingestion.Tests;

public class ContractParserTests
{
    private static ContractRecord Parse(JsonNode node)
    {
        var outcome = ContractParser.Parse(JsonSerializer.SerializeToElement(node));
        Assert.Null(outcome.RejectReason);
        return outcome.Contract!;
    }

    [Fact]
    public void Maps_the_published_fields()
    {
        var c = Parse(Contract(12014814));

        Assert.Equal(12014814, c.Id);
        Assert.Equal(2026, c.Year);
        Assert.Equal(120148140, c.ProcedureId);
        Assert.Equal("Ajuste Direto Regime Geral", c.ProcedureType);
        Assert.Equal(["Aquisição de serviços"], c.ContractTypes);
        Assert.Equal(new DateOnly(2026, 3, 2), c.PublishedOn);
        Assert.Equal(new DateOnly(2026, 2, 23), c.SignedOn);
        Assert.Equal(new DateOnly(2026, 2, 10), c.AwardDecidedOn);
        Assert.Null(c.ClosedOn);
        Assert.Equal(9000m, c.Price);
        Assert.Equal(10000m, c.BasePrice);
        Assert.Equal(0m, c.EffectivePrice);
        Assert.Equal(81, c.ExecutionDays);
        Assert.Equal(["Portugal, Braga, Barcelos"], c.Places);
        Assert.False(c.Centralised);
        Assert.Null(c.Status);
        Assert.Empty(c.Problems);
    }

    [Fact]
    public void The_main_CPV_is_the_one_marked_Principal_not_the_first()
    {
        var c = Parse(Contract(1));

        Assert.Equal("72210000-0", c.MainCpv);
        Assert.Equal(["50312000-5", "72210000-0"], c.CpvCodes);
    }

    [Fact]
    public void Without_a_Principal_CPV_the_first_one_is_used()
    {
        var c = Parse(Contract(1).With("CPV", new JsonArray(new JsonObject { ["cpvID"] = "45000000-7" })));

        Assert.Equal("45000000-7", c.MainCpv);
    }

    [Fact]
    public void Free_text_is_cleaned_and_the_repair_is_a_data_quality_problem()
    {
        var raw = "Aquisição de serviços \u0096 2024/25";
        var c = Parse(Contract(1)
            .With("objectoContrato", raw)
            .With("descContrato", "Primeira linha.\r\n\r\n\r\nSegunda linha.")
            .With("adjudicatarios", new JsonArray(Party(CompanyNif, "GonÃ§alo Exemplo, Lda."))));

        Assert.Equal("Aquisição de serviços – 2024/25", c.Object);
        Assert.Equal("Primeira linha.\n\nSegunda linha.", c.Description);
        Assert.Equal("Gonçalo Exemplo, Lda.", c.Parties.Single(p => p.Role == PartyRole.Awardee).Name);
        Assert.Equal([Problem.TextRepaired], c.Problems);

        // The raw JSON keeps the text exactly as published.
        Assert.Equal(raw, JsonDocument.Parse(c.RawJson).RootElement.GetProperty("objectoContrato").GetString());
    }

    [Fact]
    public void A_character_lost_at_the_source_is_reported()
    {
        var c = Parse(Contract(1).With("adjudicatarios", new JsonArray(Party(CompanyNif, "GALP-A\uFFFDores, S.A"))));

        Assert.Equal([Problem.TextLost], c.Problems);
    }

    [Fact]
    public void Only_spacing_to_tidy_is_not_a_problem()
    {
        var c = Parse(Contract(1).With("objectoContrato", "  Manutenção\u00A0de   equipamento\n"));

        Assert.Equal("Manutenção de equipamento", c.Object);
        Assert.Empty(c.Problems);
    }

    [Fact]
    public void Keeps_the_raw_json_and_hashes_it()
    {
        var node = Contract(1);
        var first = Parse(node);
        var again = Parse(node);
        var other = Parse(node.With("precoContratual", 9001.0));

        Assert.Equal(JsonSerializer.SerializeToElement(node).GetRawText(), first.RawJson);
        Assert.Equal(first.RawHash, again.RawHash);
        Assert.NotEqual(first.RawHash, other.RawHash);
    }

    [Fact]
    public void Classifies_parties()
    {
        var c = Parse(Contract(1).With("adjudicatarios", new JsonArray(
            Party(CompanyNif, "Exemplo, Lda."),
            Party(IndividualNif, "Pessoa Exemplo"),
            Party("-", "Outra Pessoa Exemplo"),
            Party("-", "Empresa Estrangeira S.L.", "ESP"),
            Party("B12345678", "Empresa Estrangeira S.L.", "ESP"))));

        var authority = Assert.Single(c.Parties, p => p.Role == PartyRole.Authority);
        Assert.Equal(new PartyRecord(PartyRole.Authority, 0, AuthorityNif, NifStatus.Valid, "PRT", "Câmara Municipal de Exemplo", false), authority);

        var awardees = c.Parties.Where(p => p.Role == PartyRole.Awardee).ToList();
        Assert.Equal([0, 1, 2, 3, 4], awardees.Select(p => p.Position));
        Assert.Equal(
            [NifStatus.Valid, NifStatus.Valid, NifStatus.Missing, NifStatus.Missing, NifStatus.Foreign],
            awardees.Select(p => p.NifStatus));
        Assert.Equal([false, true, true, true, false], awardees.Select(p => p.IsIndividual));
        Assert.Contains(Problem.AwardeeMissingNif, c.Problems);
    }

    [Fact]
    public void An_invalid_awardee_NIF_is_treated_as_a_possible_individual()
    {
        var c = Parse(Contract(1).With("adjudicatarios", new JsonArray(Party("500000027", "Exemplo, Lda."))));

        var awardee = Assert.Single(c.Parties, p => p.Role == PartyRole.Awardee);
        Assert.Equal(NifStatus.Invalid, awardee.NifStatus);
        Assert.True(awardee.IsIndividual);
        Assert.Contains(Problem.AwardeeInvalidNif, c.Problems);
    }

    [Theory]
    [InlineData(0.0, Problem.PriceZero)]
    [InlineData(-10.0, Problem.PriceNegative)]
    public void Flags_unusual_prices(double price, string problem) =>
        Assert.Contains(problem, Parse(Contract(1).With("precoContratual", price)).Problems);

    [Fact]
    public void Flags_a_missing_price()
    {
        var c = Parse(Contract(1).With("precoContratual", null));

        Assert.Null(c.Price);
        Assert.Contains(Problem.PriceMissing, c.Problems);
    }

    [Fact]
    public void Reads_other_date_formats_and_flags_unreadable_dates()
    {
        var c = Parse(Contract(1).With("dataCelebracaoContrato", "23-02-2026").With("dataPublicacao", "ontem"));

        Assert.Equal(new DateOnly(2026, 2, 23), c.SignedOn);
        Assert.Null(c.PublishedOn);
        Assert.Contains(Problem.InvalidDate("dataPublicacao"), c.Problems);
    }

    [Fact]
    public void A_null_awardee_list_is_a_problem_not_an_error()
    {
        var c = Parse(Contract(1).With("adjudicatarios", null).With("localExecucao", null).With("tipoContrato", null));

        Assert.DoesNotContain(c.Parties, p => p.Role == PartyRole.Awardee);
        Assert.Contains(Problem.NoAwardee, c.Problems);
        Assert.Empty(c.Places);
        Assert.Empty(c.ContractTypes);
    }

    [Fact]
    public void Unexpected_shapes_are_recorded()
    {
        var c = Parse(Contract(1).With("CPV", "72210000-0").With("precoBaseProcedimento", new JsonObject()));

        Assert.Empty(c.CpvCodes);
        Assert.Null(c.BasePrice);
        Assert.Contains(Problem.UnexpectedShapeOf("CPV"), c.Problems);
        Assert.Contains(Problem.UnexpectedShapeOf("precoBaseProcedimento"), c.Problems);
    }

    [Fact]
    public void Rejects_elements_without_a_usable_id()
    {
        Assert.Equal(ContractParser.RejectMissingId, ContractParser.Parse(JsonSerializer.SerializeToElement(Contract(1).With("idcontrato", "abc"))).RejectReason);
        Assert.Equal(ContractParser.RejectMissingId, ContractParser.Parse(JsonSerializer.SerializeToElement(Contract(1).With("idcontrato", null))).RejectReason);
        Assert.Equal(ContractParser.RejectNotAnObject, ContractParser.Parse(JsonSerializer.SerializeToElement(42)).RejectReason);
    }
}
