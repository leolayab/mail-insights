namespace MailInsights.Evals;

/// <summary>Finds the repository root (the folder with MailInsights.sln) from the working directory or the binary.</summary>
public static class RepoRoot
{
    public static string Find()
    {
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

        throw new InvalidOperationException("Repo root (MailInsights.sln) not found. Run from inside the repository.");
    }
}
