using FluentAssertions;
using MailInsights.Core.Validation;

namespace MailInsights.Tests.Unit.Core.Validation;

public class MoneyParserTests
{
    [Theory]
    // Colombian pesos: dot thousands, or an explicit COP marker.
    [InlineData("$1.250.000", "1250000", "COP")]
    [InlineData("COP 89.900", "89900", "COP")]
    [InlineData("$89.900 COP", "89900", "COP")]
    [InlineData("$125.000", "125000", "COP")]
    [InlineData("Total pagado: $1.250.000 COP", "1250000", "COP")]
    [InlineData("$89.900,50", "89900.50", "COP")]
    [InlineData("COL$ 45.300", "45300", "COP")]
    [InlineData("45.300 pesos", "45300", "COP")]
    // US dollars: comma thousands with a dot decimal, or an explicit USD marker.
    [InlineData("$1,250.00", "1250.00", "USD")]
    [InlineData("USD 45.99", "45.99", "USD")]
    [InlineData("US$45.99", "45.99", "USD")]
    [InlineData("Total charged: $1,250.00 USD", "1250.00", "USD")]
    [InlineData("Order total: $34.50 USD", "34.50", "USD")]
    [InlineData("$59.99", "59.99", "USD")]
    [InlineData("usd 1,250", "1250", "USD")]
    public void Parses_amount_and_currency(string text, string amount, string currency)
    {
        MoneyParser.TryParse(text, out var money).Should().BeTrue();

        money.Amount.Should().Be(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture));
        money.Currency.Should().Be(currency);
    }

    [Fact]
    public void Currency_marker_wins_over_separator_pattern()
    {
        // Dot-decimal looks like USD, but the COP marker decides.
        MoneyParser.TryParse("COP 45.99", out var money).Should().BeTrue();

        money.Should().Be(new Money(45.99m, "COP"));
    }

    [Fact]
    public void Bare_amount_with_a_marker_has_the_marker_currency()
    {
        MoneyParser.TryParse("USD 1250", out var money).Should().BeTrue();

        money.Should().Be(new Money(1250m, "USD"));
    }

    [Fact]
    public void Plain_integer_with_only_a_dollar_sign_has_unknown_currency()
    {
        MoneyParser.TryParse("$1250000", out var money).Should().BeTrue();

        money.Should().Be(new Money(1250000m, null));
    }

    [Fact]
    public void Conflicting_markers_have_unknown_currency()
    {
        MoneyParser.TryParse("USD 45.300 COP", out var money).Should().BeTrue();

        money.Currency.Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Gracias por tu compra")]
    [InlineData("Pedido EC-55120")]
    [InlineData("Fecha: 14/10/2026")]
    [InlineData("Tarjeta terminada en 4821")]
    [InlineData("Order 2026")]
    public void Text_without_money_is_not_parsed(string? text) =>
        MoneyParser.TryParse(text, out _).Should().BeFalse();

    [Theory]
    [InlineData("$1.25.000")]
    [InlineData("$1,2,3")]
    [InlineData("$12.3456")]
    public void Malformed_numbers_are_not_money(string text) =>
        MoneyParser.TryParse(text, out _).Should().BeFalse();

    [Fact]
    public void FindAll_returns_every_amount_in_order()
    {
        var all = MoneyParser.FindAll("Subtotal: $80.000\nEnvío: $9.900\nTotal: $89.900");

        all.Select(m => m.Money.Amount).Should().Equal(80000m, 9900m, 89900m);
        all.Should().OnlyContain(m => m.Money.Currency == "COP");
    }

    [Theory]
    [InlineData("$١٬٢٥٠")]
    [InlineData("COP ٨٩٫٩٠٠")]
    [InlineData("USD ٤٥")]
    public void Non_ascii_digits_are_not_money_and_never_throw(string text)
    {
        var act = () => MoneyParser.FindAll(text);

        act.Should().NotThrow();
        MoneyParser.TryParse(text, out _).Should().BeFalse();
    }
}
