using FluentAssertions;
using MailInsights.Core;

namespace MailInsights.Tests.Unit.Core;

public class MoneyUnitsTests
{
    [Theory]
    [InlineData("1250000", "COP", 125_000_000L)]
    [InlineData("89900.50", "COP", 8_990_050L)]
    [InlineData("1250.00", "USD", 125_000L)]
    [InlineData("45.99", "usd", 4_599L)]
    public void ToMinor_uses_two_decimals_for_cop_and_usd(string amount, string currency, long expected)
    {
        MoneyUnits.TryToMinor(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), currency, out var minor)
            .Should().BeTrue();
        minor.Should().Be(expected);
    }

    [Theory]
    [InlineData("1.005", "USD")]
    [InlineData("10", "EUR")]
    [InlineData("10", "")]
    [InlineData("-1", "USD")]
    public void ToMinor_rejects_fractional_minor_units_unknown_currencies_and_negatives(string amount, string currency)
    {
        MoneyUnits.TryToMinor(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), currency, out _)
            .Should().BeFalse();
    }

    [Fact]
    public void FromMinor_round_trips()
    {
        MoneyUnits.FromMinor(8_990_050L, "COP").Should().Be(89_900.50m);
    }

    [Theory]
    [InlineData("cop", "COP")]
    [InlineData(" USD ", "USD")]
    [InlineData("EUR", null)]
    [InlineData(null, null)]
    public void Normalize_currency(string? input, string? expected)
    {
        MoneyUnits.NormalizeCurrency(input).Should().Be(expected);
    }

    [Fact]
    public void ToMinor_rejects_amounts_too_large_for_minor_units_without_throwing()
    {
        MoneyUnits.TryToMinor(decimal.MaxValue, "USD", out _).Should().BeFalse();
        MoneyUnits.TryToMinor((decimal)long.MaxValue, "COP", out _).Should().BeFalse();
        MoneyUnits.TryToMinor(92_233_720_368_547_758.07m, "USD", out var max).Should().BeTrue();
        max.Should().Be(long.MaxValue);
    }
}
