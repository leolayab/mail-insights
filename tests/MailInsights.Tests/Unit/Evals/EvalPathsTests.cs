using FluentAssertions;
using MailInsights.Evals;

namespace MailInsights.Tests.Unit.Evals;

/// <summary>Compare inputs: relative paths work from the current folder or, as in Docker (/app vs /repo), the repo root.</summary>
public sealed class EvalPathsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mi-root-").FullName;
    private readonly string _cwd = Directory.CreateTempSubdirectory("mi-cwd-").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        Directory.Delete(_cwd, recursive: true);
    }

    private string Touch(string folder, string relative)
    {
        var path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{}");
        return path;
    }

    [Fact]
    public void Relative_path_missing_in_the_current_folder_is_found_under_the_repo_root()
    {
        var expected = Touch(_root, Path.Combine("evals", "results-a.json"));

        EvalPaths.ResolveInput("evals/results-a.json", _cwd, _root).Should().Be(expected);
    }

    [Fact]
    public void Relative_path_that_exists_in_the_current_folder_wins()
    {
        var expected = Touch(_cwd, Path.Combine("evals", "results-a.json"));
        Touch(_root, Path.Combine("evals", "results-a.json"));

        EvalPaths.ResolveInput("evals/results-a.json", _cwd, _root).Should().Be(expected);
    }

    [Fact]
    public void Absolute_path_is_kept_and_a_missing_file_resolves_to_the_current_folder()
    {
        var absolute = Touch(_root, "x.json");

        EvalPaths.ResolveInput(absolute, _cwd, _root).Should().Be(absolute);
        EvalPaths.ResolveInput("missing.json", _cwd, _root).Should().Be(Path.Combine(_cwd, "missing.json"));
        EvalPaths.ResolveInput("missing.json", _cwd, root: null).Should().Be(Path.Combine(_cwd, "missing.json"));
    }
}
