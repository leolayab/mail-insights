using FluentAssertions;
using MailInsights.Api;
using MailInsights.Api.Runs;
using MailInsights.Api.Telemetry;
using MailInsights.Data.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MailInsights.Tests.Unit.Api;

public sealed class TelemetrySettingsTests
{
    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = "/";

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IConfiguration Config(string? value) => new ConfigurationBuilder()
        .AddInMemoryCollection(value is null ? [] : [new("Telemetry:EnableSensitiveData", value)])
        .Build();

    [Theory]
    [InlineData("Development", "true", true)]
    [InlineData("Development", "false", false)]
    [InlineData("Development", null, false)]
    [InlineData("Production", "true", false)]
    [InlineData("Production", null, false)]
    [InlineData("Testing", "true", false)]
    [InlineData("Staging", "true", false)]
    public void Sensitive_data_needs_Development_and_the_explicit_setting(string environment, string? setting, bool expected) =>
        TelemetrySettings.SensitiveDataEnabled(new Env(environment), Config(setting)).Should().Be(expected);

    [Theory]
    [InlineData("http://aspire-dashboard:18889", "http://aspire-dashboard:18889")]
    [InlineData("https://user:secret@collector.example:4317/v1/traces?api-key=abc", "https://collector.example:4317")]
    [InlineData("https://collector.example", "https://collector.example:443")]
    [InlineData("not a url", "(invalid endpoint)")]
    public void The_logged_export_endpoint_has_no_credentials_path_or_query(string configured, string expected) =>
        TelemetrySetup.SafeEndpoint(configured).Should().Be(expected);

    [Theory]
    [InlineData("local-user", "local-user", false)]
    [InlineData("leo-laptop", "leo-laptop", false)]
    [InlineData(null, "local-user", false)]
    [InlineData("  ", "local-user", false)]
    [InlineData("someone@example.com", "local-user", true)]
    public void TriggeredBy_is_pseudonymous(string? configured, string expected, bool replaced)
    {
        RunIdentity.Resolve(configured, out var wasReplaced).Should().Be(expected);
        wasReplaced.Should().Be(replaced);
    }

    [Theory]
    [InlineData("dashboard", TriggerSource.Dashboard)]
    [InlineData("Dashboard", TriggerSource.Dashboard)]
    [InlineData("script", TriggerSource.Api)]
    [InlineData(null, TriggerSource.Api)]
    public void Only_the_dashboard_client_header_means_Dashboard(string? header, TriggerSource expected)
    {
        var identity = new RunIdentity(Options.Create(new AppOptions()), NullLogger<RunIdentity>.Instance);

        var trigger = identity.For(header);

        trigger.Source.Should().Be(expected);
        trigger.TriggeredBy.Should().Be("local-user");
    }
}
