using FluentAssertions;
using MailInsights.Core.Text;

namespace MailInsights.Tests.Unit.Core.Text;

public class TextNormalizerTests
{
    [Theory]
    [InlineData("Confirmación  DE", "confirmacion de")]
    [InlineData("  Total\n\tPAGADO:  $1.250.000 ", "total pagado: $1.250.000")]
    [InlineData("Año Ñandú", "ano nandu")]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    public void Lowercases_removes_accents_and_collapses_whitespace(string? input, string expected) =>
        TextNormalizer.Normalize(input).Should().Be(expected);

    [Fact]
    public void Precomposed_and_decomposed_accents_normalize_the_same() =>
        TextNormalizer.Normalize("Bogotá").Should().Be(TextNormalizer.Normalize("Bogotá"));
}
