using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Data.Config;

/// <summary>JSON for configuration files: camelCase, enums as names, readable output.</summary>
public static class ConfigJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Reads a document; malformed JSON is an <see cref="InvalidDataException"/> with the parser's message.</summary>
    public static ConfigDocument? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ConfigDocument>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Invalid configuration file: " + ex.Message, ex);
        }
    }
}

/// <summary>
/// Seeds the FICTIONAL demo set (categories with fixed ids, plus the rules, trusted senders and settings of
/// data/demo/demo-config.json) into a temporary database. Tests and evals only; never called on a real database.
/// </summary>
public static class DemoConfigSeeder
{
    public static async Task SeedAsync(AppDbContext db, string fixturePath, TimeProvider time, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(time);
        if (!await db.Categories.AnyAsync(c => !c.IsSystem, ct).ConfigureAwait(false))
        {
            await DemoCategorySeeder.SeedDemoAsync(db, time.GetUtcNow().UtcDateTime, ct).ConfigureAwait(false);
        }

        var document = ConfigJson.Parse(await File.ReadAllTextAsync(fixturePath, ct).ConfigureAwait(false));
        var (_, errors) = await new ConfigTransfer(db, time).ImportAsync(document, ImportMode.Merge, ct).ConfigureAwait(false);
        if (errors.Count > 0)
        {
            throw new InvalidDataException("Invalid demo configuration: " + string.Join("; ", errors.Select(e => $"{e.Key}: {string.Join(" ", e.Value)}")));
        }
    }
}
