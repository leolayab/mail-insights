using FluentAssertions;
using MailInsights.Data;
using MailInsights.Ops;

namespace MailInsights.Tests.Unit.Ops;

public sealed class OpsOptionsTests
{
    [Fact]
    public void Defaults_are_the_docker_paths()
    {
        var options = OpsOptions.FromEnvironment(_ => null);

        options.DatabasePath.Should().Be(Path.GetFullPath("/data/mailinsights.db"));
        options.BackupFolder.Should().Be(Path.GetFullPath("/backups"));
        options.ApiUrl.Should().Be(OpsOptions.DefaultApiUrl);
        options.TimeZone.Id.Should().Be("America/Bogota");
    }

    [Fact]
    public void Environment_overrides_and_an_empty_api_url_skips_the_check()
    {
        var env = new Dictionary<string, string?>
        {
            ["Database__Path"] = "/x/db.sqlite",
            ["Backup__Path"] = "/y",
            ["MAILINSIGHTS_API_URL"] = " ",
            ["App__TimeZone"] = "Europe/Madrid",
        };

        var options = OpsOptions.FromEnvironment(k => env.GetValueOrDefault(k));

        options.DatabasePath.Should().Be(Path.GetFullPath("/x/db.sqlite"));
        options.BackupFolder.Should().Be(Path.GetFullPath("/y"));
        options.ApiUrl.Should().BeNull();
        options.TimeZone.Id.Should().Be("Europe/Madrid");
    }

    [Fact]
    public void Known_migrations_are_the_builds_migrations_in_order()
    {
        var migrations = DataSetup.KnownMigrations();

        migrations.Should().NotBeEmpty().And.BeInAscendingOrder(StringComparer.Ordinal);
        migrations[0].Should().Be("20261119171638_InitialCreate");
    }
}
