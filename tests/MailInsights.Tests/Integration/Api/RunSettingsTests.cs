using FluentAssertions;
using MailInsights.Api;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace MailInsights.Tests.Integration.Api;

[Trait("Category", "Integration")]
public sealed class RunSettingsTests
{
    [Fact]
    public void Runs_read_20_emails_per_mailbox_and_30_gmail_days_by_default()
    {
        using var factory = new ApiFactory { MaxEmailsPerAccount = null };

        var options = factory.Services.GetRequiredService<IOptions<RunsOptions>>().Value;

        options.MaxEmailsPerAccount.Should().Be(20);
        options.GmailInitialSinceDays.Should().Be(30);
    }

    [Fact]
    public void The_per_mailbox_cap_can_be_overridden_in_configuration()
    {
        using var factory = new ApiFactory { MaxEmailsPerAccount = 75 };

        factory.Services.GetRequiredService<IOptions<RunsOptions>>().Value.MaxEmailsPerAccount.Should().Be(75);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public void An_out_of_range_cap_stops_startup_with_a_clear_message(int value)
    {
        using var factory = new ApiFactory { MaxEmailsPerAccount = value };

        var act = () => factory.Services.GetRequiredService<IOptions<RunsOptions>>();

        act.Should().Throw<OptionsValidationException>().WithMessage("*Runs:MaxEmailsPerAccount must be between 1 and 200*");
    }
}
