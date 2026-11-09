namespace MailInsights.Mcp;

/// <summary>Resolves the email folder from --data &lt;path&gt; (or --data=&lt;path&gt;), then MAIL_DATA_PATH.</summary>
public static class MailDataPath
{
    public const string ArgumentName = "--data";
    public const string EnvironmentVariable = "MAIL_DATA_PATH";

    public static string Resolve(IReadOnlyList<string> args, Func<string, string?> getEnvironmentVariable)
    {
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == ArgumentName && i + 1 < args.Count && !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                return Path.GetFullPath(args[i + 1]);
            }

            if (args[i].StartsWith(ArgumentName + "=", StringComparison.Ordinal))
            {
                var value = args[i][(ArgumentName.Length + 1)..];
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return Path.GetFullPath(value);
                }
            }
        }

        var fromEnv = getEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return Path.GetFullPath(fromEnv);
        }

        throw new InvalidOperationException(
            $"No email folder configured. Pass {ArgumentName} <path> or set {EnvironmentVariable}.");
    }
}
