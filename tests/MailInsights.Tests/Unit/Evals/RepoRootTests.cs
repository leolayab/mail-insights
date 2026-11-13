using FluentAssertions;
using MailInsights.Evals;

namespace MailInsights.Tests.Unit.Evals;

public class RepoRootTests
{
    [Fact]
    public void Uses_the_environment_variable_when_set()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;

        RepoRoot.Find(name => name == RepoRoot.EnvironmentVariable ? folder : null)
            .Should().Be(Path.GetFullPath(folder));
    }

    [Fact]
    public void Environment_variable_pointing_to_a_missing_folder_fails()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        var act = () => RepoRoot.Find(_ => missing);

        act.Should().Throw<DirectoryNotFoundException>().WithMessage($"*{RepoRoot.EnvironmentVariable}*");
    }

    [Fact]
    public void Falls_back_to_the_folder_with_the_solution()
    {
        RepoRoot.Find(_ => null).Should().Be(RepoPaths.Root);
    }
}
