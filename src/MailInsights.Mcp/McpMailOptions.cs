using MailInsights.Data;
using MailInsights.Mail.Gmail;
using Microsoft.Extensions.Configuration;

namespace MailInsights.Mcp;

/// <summary>Which mailboxes the MCP server reads.</summary>
public enum McpMailSource
{
    /// <summary>Only the Json demo dataset (the default). The database and the key ring are never touched.</summary>
    Json,

    /// <summary>
    /// Every mailbox connected in the dashboard (Settings), read from the API's database opened read-only, with refresh
    /// tokens decrypted by the shared Data Protection key ring. Explicit opt-in: real email reaches the MCP client.
    /// </summary>
    Accounts,
}

/// <summary>MCP server settings. Section "Mcp" plus the shared Database, DataProtection and Gmail settings.</summary>
public sealed class McpMailOptions
{
    public const string SectionName = "Mcp";

    /// <summary>Mcp:MailSource; Json unless set to Accounts.</summary>
    public McpMailSource MailSource { get; set; } = McpMailSource.Json;

    /// <summary>The Json demo dataset folder (--data or MAIL_DATA_PATH).</summary>
    public string DataPath { get; set; } = string.Empty;

    /// <summary>Database:Path, the API's SQLite file (Accounts only).</summary>
    public string DatabasePath { get; set; } = DatabaseOptions.DefaultPath;

    /// <summary>DataProtection:KeysPath; defaults to the "keys" folder next to the database, as in the API.</summary>
    public string? KeysPath { get; set; }

    /// <summary>Gmail settings (client id and secret from GOOGLE_CLIENT_ID / GOOGLE_CLIENT_SECRET), needed to refresh tokens.</summary>
    public GmailOptions Gmail { get; set; } = new();

    /// <summary>Test hook: the primary handler for every Google call (Gmail API and OAuth). Null uses the network.</summary>
    public Func<HttpMessageHandler>? GoogleHandler { get; set; }

    public string ResolvedKeysPath => !string.IsNullOrWhiteSpace(KeysPath)
        ? Path.GetFullPath(KeysPath)
        : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(DatabasePath))!, "keys");

    /// <summary>Reads the settings from configuration (environment variables in Docker).</summary>
    public static McpMailOptions FromConfiguration(IConfiguration configuration, string dataPath)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var source = configuration[$"{SectionName}:{nameof(MailSource)}"];
        var options = new McpMailOptions
        {
            DataPath = dataPath,
            MailSource = string.IsNullOrWhiteSpace(source)
                ? McpMailSource.Json
                : Enum.TryParse<McpMailSource>(source.Trim(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
                    ? parsed
                    : throw new InvalidOperationException($"{SectionName}:{nameof(MailSource)} must be Json or Accounts (got '{source}')."),
            DatabasePath = configuration[$"{DatabaseOptions.SectionName}:Path"] is { Length: > 0 } db ? db : DatabaseOptions.DefaultPath,
            KeysPath = configuration["DataProtection:KeysPath"],
        };
        configuration.GetSection(GmailOptions.SectionName).Bind(options.Gmail);
        options.Gmail.ClientId = FirstSet(options.Gmail.ClientId, configuration["GOOGLE_CLIENT_ID"]);
        options.Gmail.ClientSecret = FirstSet(options.Gmail.ClientSecret, configuration["GOOGLE_CLIENT_SECRET"]);
        return options;
    }

    private static string FirstSet(string? value, string? fallback) =>
        !string.IsNullOrWhiteSpace(value) ? value.Trim() : fallback?.Trim() ?? string.Empty;
}
