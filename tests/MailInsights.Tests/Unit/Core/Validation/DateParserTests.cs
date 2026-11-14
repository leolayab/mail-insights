using FluentAssertions;
using MailInsights.Core.Validation;

namespace MailInsights.Tests.Unit.Core.Validation;

public class DateParserTests
{
    [Theory]
    [InlineData("14/10/2026")]
    [InlineData("2026-10-14")]
    [InlineData("14 de octubre de 2026")]
    [InlineData("14 de Octubre del 2026")]
    [InlineData("Oct 14, 2026")]
    [InlineData("October 14, 2026")]
    [InlineData("Oct. 14 2026")]
    [InlineData("Fecha: 14/10/2026 a las 19:30")]
    [InlineData("Order date: October 14, 2026")]
    public void Parses_supported_formats(string text)
    {
        DateParser.TryParse(text, out var date).Should().BeTrue();

        date.Should().Be(new DateOnly(2026, 10, 14));
    }

    [Theory]
    [InlineData("7/9/2026", 2026, 9, 7)]
    [InlineData("3 de septiembre de 2026", 2026, 9, 3)]
    [InlineData("3 de setiembre de 2026", 2026, 9, 3)]
    [InlineData("1 de enero de 2026", 2026, 1, 1)]
    [InlineData("September 7, 2026", 2026, 9, 7)]
    [InlineData("Sept 7, 2026", 2026, 9, 7)]
    [InlineData("Dec 31, 2025", 2025, 12, 31)]
    public void Parses_other_days_and_months(string text, int year, int month, int day)
    {
        DateParser.TryParse(text, out var date).Should().BeTrue();

        date.Should().Be(new DateOnly(year, month, day));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Sin fecha")]
    [InlineData("31/02/2026")]
    [InlineData("2026-13-01")]
    [InlineData("6 de noviembre")]
    [InlineData("14 de octubrex de 2026")]
    [InlineData("$1.250.000")]
    public void Rejects_missing_or_invalid_dates(string? text) =>
        DateParser.TryParse(text, out _).Should().BeFalse();

    [Fact]
    public void Returns_the_first_date_in_the_text()
    {
        DateParser.TryParse("Vuelo 2026-11-06, compra el 14/10/2026", out var date).Should().BeTrue();

        date.Should().Be(new DateOnly(2026, 11, 6));
    }

    [Theory]
    [InlineData("١٤/١٠/٢٠٢٦")]
    [InlineData("٢٠٢٦-١٠-١٤")]
    [InlineData("١٤ de octubre de ٢٠٢٦")]
    public void Non_ascii_digits_are_not_dates_and_never_throw(string text)
    {
        var act = () => DateParser.TryParse(text, out _);

        act.Should().NotThrow();
        DateParser.TryParse(text, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("Periodo: 01/09/2026 - 30/09/2026", 2026, 9)]
    [InlineData("resumen de tu portafolio para julio de 2026", 2026, 7)]
    [InlineData("Extracto de cuenta - agosto 2026", 2026, 8)]
    [InlineData("Your September 2026 statement is ready", 2026, 9)]
    [InlineData("the period September 1 - September 30, 2026", 2026, 9)]
    [InlineData("vence el 20/10/2026", 2026, 10)]
    public void Month_is_read_from_a_date_or_a_month_name_with_year(string text, int year, int month)
    {
        DateParser.TryParseMonth(text, out var y, out var m).Should().BeTrue();

        (y, m).Should().Be((year, month));
    }

    [Theory]
    [InlineData("Tu saldo es bajo")]
    [InlineData("tercer trimestre de 2026")]
    [InlineData("de 2026")]
    public void Text_without_a_month_and_year_has_no_month(string text) =>
        DateParser.TryParseMonth(text, out _, out _).Should().BeFalse();

    [Theory]
    [InlineData("Tu extracto del tercer trimestre de 2026", 2026, 3)]
    [InlineData("third quarter of 2026", 2026, 3)]
    [InlineData("Q3 2026", 2026, 3)]
    [InlineData("2026-Q4", 2026, 4)]
    [InlineData("primer trimestre del 2027", 2027, 1)]
    public void Quarter_is_read_from_ordinal_words_or_q_notation(string text, int year, int quarter)
    {
        DateParser.TryParseQuarter(text, out var y, out var q).Should().BeTrue();

        (y, q).Should().Be((year, quarter));
    }
}
