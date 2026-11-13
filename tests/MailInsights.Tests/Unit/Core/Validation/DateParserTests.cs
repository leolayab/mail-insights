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
}
