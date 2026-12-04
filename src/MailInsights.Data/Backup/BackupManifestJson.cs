using System.Text.Json;
using System.Text.Json.Serialization;
using MailInsights.Core.Backup;

namespace MailInsights.Data.Backup;

/// <summary>Reads and writes <c>manifest.json</c> (camelCase, enums as strings, indented so it is readable by hand).</summary>
public static class BackupManifestJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static async Task WriteAsync(Stream stream, BackupManifest manifest, CancellationToken ct) =>
        await JsonSerializer.SerializeAsync(stream, manifest, Options, ct).ConfigureAwait(false);

    /// <summary>Null when the content is not a manifest.</summary>
    public static async Task<BackupManifest?> ReadAsync(Stream stream, CancellationToken ct)
    {
        try
        {
            var manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(stream, Options, ct).ConfigureAwait(false);
            return manifest is { DatabaseSha256: not null, RowCounts: not null, TimeZone: not null, TriggeredBy: not null, IntegrityCheck: not null }
                ? manifest
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
