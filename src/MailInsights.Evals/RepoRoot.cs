namespace MailInsights.Evals;

/// <summary>
/// Finds the folder that holds data/, config/ and evals/: MAILINSIGHTS_ROOT when set (containers),
/// otherwise the folder with MailInsights.sln, searched up from the working directory or the binary.
/// </summary>
public static class RepoRoot
{
    public const string EnvironmentVariable = "MAILINSIGHTS_ROOT";

    public static string Find() => Find(Environment.GetEnvironmentVariable);

    public static string Find(Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

        var fromEnv = getEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            var root = Path.GetFullPath(fromEnv);
            return Directory.Exists(root)
                ? root
                : throw new DirectoryNotFoundException($"{EnvironmentVariable} points to a missing folder: {root}");
        }

        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "MailInsights.sln")))
                {
                    return dir.FullName;
                }
            }
        }

        throw new InvalidOperationException(
            $"Repo root (MailInsights.sln) not found. Run from inside the repository or set {EnvironmentVariable}.");
    }
}
