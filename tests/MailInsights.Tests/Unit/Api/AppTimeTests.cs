using FluentAssertions;
using MailInsights.Api;

namespace MailInsights.Tests.Unit.Api;

public class AppTimeTests
{
    private static readonly TimeZoneInfo Bogota = AppTime.ResolveZone("America/Bogota");

    [Theory]
    [InlineData("2026-08-01", "2026-08-01T05:00:00Z")]
    [InlineData("2026-08-01T08:30", "2026-08-01T13:30:00Z")]
    [InlineData("2026-08-01T00:00:00-05:00", "2026-08-01T05:00:00Z")]
    [InlineData("2026-08-01T00:00:00Z", "2026-08-01T00:00:00Z")]
    [InlineData(" 2026-08-01 ", "2026-08-01T05:00:00Z")]
    public void A_date_without_offset_is_midnight_in_the_app_time_zone(string text, string expectedUtc)
    {
        AppTime.TryParseInstant(text, Bogota, out var instant).Should().BeTrue();
        instant.Should().Be(DateTimeOffset.Parse(expectedUtc, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("yesterday")]
    [InlineData("2026-13-01")]
    public void Invalid_text_is_rejected(string text)
    {
        AppTime.TryParseInstant(text, Bogota, out _).Should().BeFalse();
    }
}
