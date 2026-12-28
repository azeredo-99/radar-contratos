using Radar.Ingestion.Parsing;

namespace Radar.Ingestion.Tests;

// The inputs are real cases from the Portal BASE files (2012–2026), shortened.
public class TextCleanerTests
{
    [Theory]
    [InlineData("Aquisição de serviços de consultoria \u0096 2024/25", "Aquisição de serviços de consultoria – 2024/25")]
    [InlineData("Agenciamento do grupo \u0093Clã\u0094", "Agenciamento do grupo “Clã”")]
    [InlineData("Jornal da Madeira\u0092s agenda", "Jornal da Madeira’s agenda")]
    [InlineData("Lote 1 \u0097 Lisboa", "Lote 1 — Lisboa")]
    public void Windows1252_punctuation_read_as_Latin1_becomes_that_punctuation(string raw, string expected)
    {
        var (text, issues) = TextCleaner.Line(raw);

        Assert.Equal(expected, text);
        Assert.Equal(TextIssues.Repaired, issues);
    }

    [Fact]
    public void The_five_codes_Windows1252_leaves_undefined_are_removed()
    {
        Assert.Equal("ab", TextCleaner.Line("a\u0081\u008D\u008F\u0090\u009Db").Text);
    }

    [Theory]
    [InlineData("GonÃ§alo Filipe Correia Vilela", "Gonçalo Filipe Correia Vilela")]
    [InlineData("Carlos Manuel Coelho RevÃ©s", "Carlos Manuel Coelho Revés")]
    [InlineData("sofia afonso leitÃ£o", "sofia afonso leitão")]
    [InlineData("Convite ao abrigo de vÃ¡rio(s) acordo(s)-quadro", "Convite ao abrigo de vário(s) acordo(s)-quadro")]
    [InlineData("SERVIÃ\u0087OS", "SERVIÇOS")] // capital letters have a C1 continuation byte
    [InlineData("Lote 2 â€“ manutenÃ§Ã£o", "Lote 2 – manutenção")] // read as Windows-1252
    [InlineData("Ana Cristina Freitas Peixoto Miranda Mesquita MourÃƒÂ£o", "Ana Cristina Freitas Peixoto Miranda Mesquita Mourão")] // encoded twice
    [InlineData("ClÃƒÂ\u00ADnica VeterinÃƒÂ¡ria", "Clínica Veterinária")] // encoded twice, with a soft hyphen in the middle
    [InlineData("AmbiÃ§Ãµes DÂ´Outrora Unipessoal, Lda.", "Ambições D´Outrora Unipessoal, Lda.")]
    public void UTF8_read_as_Latin1_or_Windows1252_is_decoded_again(string raw, string expected)
    {
        var (text, issues) = TextCleaner.Line(raw);

        Assert.Equal(expected, text);
        Assert.Equal(TextIssues.Repaired, issues);
    }

    [Theory]
    [InlineData("Arranjos urbanísticos no Centro de Saúde")]
    [InlineData("SÃO JOÃO DA MADEIRA")] // Ã followed by a capital letter is Portuguese, not broken UTF-8
    [InlineData("Município de Vila Nova de Famalicão — 1.ª fase, nº 3")]
    [InlineData("Mjällby, Västerås, Ærø")]
    public void Correct_text_is_left_as_it_is(string raw)
    {
        var (text, issues) = TextCleaner.Line(raw);

        Assert.Equal(raw, text);
        Assert.Equal(TextIssues.None, issues);
    }

    [Fact]
    public void A_character_already_lost_by_the_publisher_is_kept_and_reported()
    {
        var (text, issues) = TextCleaner.Line("GALP-A\uFFFDores, S.A");

        Assert.Equal("GALP-A\uFFFDores, S.A", text);
        Assert.Equal(TextIssues.Lost, issues);
    }

    [Theory]
    [InlineData("Saúde e Bem\u0001Estar", "Saúde e Bem Estar")]
    [InlineData("ISCTE\u001FINSTITUTO", "ISCTE INSTITUTO")]
    public void Other_control_characters_become_a_space(string raw, string expected)
    {
        var (text, issues) = TextCleaner.Line(raw);

        Assert.Equal(expected, text);
        Assert.Equal(TextIssues.None, issues);
    }

    [Theory]
    [InlineData("Serviços\u00A0de limpeza", "Serviços de limpeza")]
    [InlineData("10\u202F000 unidades", "10 000 unidades")]
    [InlineData("Manu\u200Btenção", "Manutenção")]
    [InlineData("Manu\u00ADtenção", "Manutenção")]
    [InlineData("\uFEFFAquisição", "Aquisição")]
    [InlineData("  Aquisição   de\tserviços  ", "Aquisição de serviços")]
    [InlineData("Aquisição de\r\nserviços\nde limpeza", "Aquisição de serviços de limpeza")]
    public void A_line_gets_plain_single_spaces(string raw, string expected)
    {
        Assert.Equal(expected, TextCleaner.Line(raw).Text);
    }

    [Fact]
    public void A_block_keeps_its_lines_and_at_most_one_blank_line_between_paragraphs()
    {
        var raw = "  Primeiro   parágrafo.\r\nContinua aqui.  \r\n\r\n\r\n\r\n\tSegundo parágrafo.\n\n";

        Assert.Equal("Primeiro parágrafo.\nContinua aqui.\n\nSegundo parágrafo.", TextCleaner.Block(raw).Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \u00A0\u200B \t ")]
    public void Empty_or_blank_text_is_null(string? raw)
    {
        Assert.Null(TextCleaner.Line(raw).Text);
        Assert.Null(TextCleaner.Block(raw).Text);
    }

    [Fact]
    public void Cleaning_twice_gives_the_same_text()
    {
        string[] samples =
        [
            "GonÃ§alo \u0096 Revés", "Bem\u0001Estar\u00A0 e  \r\n mais", "SERVIÃ\u0087OS â€“ Lote", "GALP-A\uFFFDores",
        ];

        foreach (var raw in samples)
        {
            var once = TextCleaner.Line(raw).Text;
            var twice = TextCleaner.Line(once).Text;
            Assert.Equal(once, twice);
            Assert.Equal(TextIssues.None, TextCleaner.Line(once).Issues & TextIssues.Repaired);
        }
    }
}
