using FluentAssertions;
using MailInsights.Mail;

namespace MailInsights.Tests.Unit.Mail;

public class AccountAddressTests
{
    [Theory]
    [InlineData("leo.example@gmail.com", "l***@gmail.com")]
    [InlineData("  A@Example.COM ", "A***@example.com")]
    [InlineData("no-at-sign", "***")]
    [InlineData("@gmail.com", "***")]
    [InlineData("x@", "***")]
    [InlineData(null, "***")]
    public void Masks_all_but_the_first_letter_and_the_domain(string? address, string expected)
    {
        AccountAddress.Mask(address).Should().Be(expected);
    }

    [Fact]
    public void Scopes_must_be_exactly_the_requested_ones()
    {
        var settings = new OAuthProviderSettings(
            new Uri("https://auth.example"), new Uri("https://token.example"), null, "id", "secret", new Uri("http://localhost/cb"),
            ["https://www.googleapis.com/auth/gmail.readonly"], new Dictionary<string, string>());

        settings.GrantedExactly(["https://www.googleapis.com/auth/gmail.readonly"]).Should().BeTrue();
        settings.GrantedExactly(["https://www.googleapis.com/auth/gmail.readonly", "openid"]).Should().BeFalse();
        settings.GrantedExactly([]).Should().BeFalse();
    }
}
