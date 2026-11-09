using FluentAssertions;
using MailInsights.Mcp;

namespace MailInsights.Tests.Unit.Mcp;

public class MailDataPathTests
{
    private static string? NoEnv(string _) => null;

    [Fact]
    public void Data_argument_wins_over_environment_variable()
    {
        var path = MailDataPath.Resolve(["--data", "from-arg"], _ => "from-env");

        path.Should().Be(Path.GetFullPath("from-arg"));
    }

    [Fact]
    public void Data_argument_with_equals_is_supported()
    {
        MailDataPath.Resolve(["--data=x/y"], NoEnv).Should().Be(Path.GetFullPath("x/y"));
    }

    [Fact]
    public void Falls_back_to_environment_variable()
    {
        var path = MailDataPath.Resolve([], name => name == "MAIL_DATA_PATH" ? "from-env" : null);

        path.Should().Be(Path.GetFullPath("from-env"));
    }

    [Fact]
    public void Throws_when_nothing_is_configured()
    {
        var act = () => MailDataPath.Resolve(["--data"], NoEnv);

        act.Should().Throw<InvalidOperationException>().WithMessage("*--data*MAIL_DATA_PATH*");
    }
}
