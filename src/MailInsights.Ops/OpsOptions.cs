namespace MailInsights.Ops;

/// <summary>Where things are. From environment variables, with the Docker paths as defaults.</summary>
public sealed record OpsOptions(string DatabasePath, string BackupFolder, string? ApiUrl, TimeZoneInfo TimeZone, string? KeysPath = null)
{
    public const string DefaultDatabasePath = "/data/mailinsights.db";

    public const string DefaultBackupFolder = "/backups";

    /// <summary>Outside Docker the API listens on 5265 (dotnet run); compose sets http://api:8080.</summary>
    public const string DefaultApiUrl = "http://localhost:5265";

    /// <summary>Data Protection key folder restore adds the backup's keys to: DataProtection__KeysPath, or "keys" next to the database.</summary>
    public string KeysFolder => MailInsights.Data.DataSetup.KeysFolder(DatabasePath, KeysPath);

    /// <summary>Database__Path, Backup__Path, MAILINSIGHTS_API_URL (empty skips the "API is stopped" check), App__TimeZone, DataProtection__KeysPath.</summary>
    public static OpsOptions FromEnvironment(Func<string, string?> env)
    {
        ArgumentNullException.ThrowIfNull(env);
        var zoneId = Value(env("App__TimeZone")) ?? "America/Bogota";
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var found) ? found : TimeZoneInfo.Utc;
        var apiUrl = env("MAILINSIGHTS_API_URL");
        return new OpsOptions(
            Path.GetFullPath(Value(env("Database__Path")) ?? DefaultDatabasePath),
            Path.GetFullPath(Value(env("Backup__Path")) ?? DefaultBackupFolder),
            apiUrl is null ? DefaultApiUrl : Value(apiUrl),
            zone,
            Value(env("DataProtection__KeysPath")));
    }

    private static string? Value(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
