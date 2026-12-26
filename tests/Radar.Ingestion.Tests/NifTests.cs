using Radar.Ingestion.Parsing;

namespace Radar.Ingestion.Tests;

public class NifTests
{
    [Theory]
    [InlineData("600000010")]
    [InlineData("500000026")]
    [InlineData("234567899")]
    [InlineData("451234561")]
    [InlineData("100000002")]
    public void Accepts_numbers_with_a_correct_check_digit(string nif) =>
        Assert.True(Nif.HasValidCheckDigit(nif));

    [Theory]
    [InlineData("600000011")] // wrong check digit
    [InlineData("60000001")] // eight digits
    [InlineData("6000000100")] // ten digits
    [InlineData("60000001A")]
    [InlineData("")]
    public void Rejects_anything_else(string nif) =>
        Assert.False(Nif.HasValidCheckDigit(nif));

    [Theory]
    [InlineData("-")]
    [InlineData("--")]
    [InlineData("  ")]
    [InlineData(null)]
    public void Dash_and_empty_mean_missing(string? raw) =>
        Assert.Equal((null, NifStatus.Missing), Nif.Classify(raw, "PRT"));

    [Fact]
    public void Identifiers_of_other_countries_are_kept_as_published() =>
        Assert.Equal(("B12345678", NifStatus.Foreign), Nif.Classify(" B12345678 ", "ESP"));

    [Fact]
    public void A_missing_country_is_read_as_Portugal()
    {
        Assert.Equal(("500000026", NifStatus.Valid), Nif.Classify("500000026", null));
        Assert.Equal(("500000027", NifStatus.Invalid), Nif.Classify("500000027", ""));
    }

    [Theory]
    [InlineData("100000002", true)]
    [InlineData("234567899", true)]
    [InlineData("451234561", true)]
    [InlineData("500000026", false)]
    [InlineData("600000010", false)]
    [InlineData("987654322", false)]
    public void Individuals_are_recognised_by_prefix(string nif, bool individual) =>
        Assert.Equal(individual, Nif.BelongsToIndividual(nif));
}
