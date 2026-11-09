namespace MailInsights.Core;

public static class MailLimits
{
    public const int DefaultListLimit = 50;
    public const int MaxListLimit = 200;
    public const int MaxSnippetLength = 200;

    /// <summary>Clamps a requested page size to 1..<see cref="MaxListLimit"/>.</summary>
    public static int ClampListLimit(int limit) => Math.Clamp(limit, 1, MaxListLimit);
}
