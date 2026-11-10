namespace MailInsights.Tests.Support;

internal static class RepoPaths
{
    public static string Root { get; } = FindRoot();

    public static string EmailsFolder => Path.Combine(Root, "data", "emails");

    public static string LabelsFile => Path.Combine(Root, "data", "labels.json");

    public static string RulesFile => Path.Combine(Root, "config", "rules.json");

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MailInsights.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repo root (MailInsights.sln) not found.");
    }
}
