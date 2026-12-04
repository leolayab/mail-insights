namespace MailInsights.Tests.Support;

internal static class RepoPaths
{
    public static string Root { get; } = FindRoot();

    public static string EmailsFolder => Path.Combine(Root, "data", "emails");

    public static string LabelsFile => Path.Combine(Root, "data", "labels.json");

    /// <summary>The FICTIONAL demo rules, trusted senders and settings (export format).</summary>
    public static string DemoConfigFile => Path.Combine(Root, "data", "demo", "demo-config.json");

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
