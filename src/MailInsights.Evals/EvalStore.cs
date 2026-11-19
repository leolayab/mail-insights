using System.Text.Json;
using System.Text.Json.Serialization;

namespace MailInsights.Evals;

/// <summary>Reads labels and thresholds, and reads and writes evals/results-*.json.</summary>
public static class EvalStore
{
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static async Task<IReadOnlyList<EvalLabel>> LoadLabelsAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var labels = await JsonSerializer.DeserializeAsync<List<EvalLabel>>(stream, JsonOptions, ct).ConfigureAwait(false);
        return labels is { Count: > 0 } ? labels : throw new InvalidDataException($"No labels in {path}");
    }

    public static EvalThresholds LoadThresholds(string path) =>
        JsonSerializer.Deserialize<EvalThresholds>(File.ReadAllText(path), JsonOptions)
        ?? throw new InvalidDataException($"No thresholds in {path}");

    public static async Task SaveResultsAsync(string path, EvalResultsFile results, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(results, JsonOptions) + "\n", ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Saves to {baseName}.json in <paramref name="folder"/>, or {baseName}-2.json, -3... when that name is taken.
    /// The file is created with CreateNew, so an existing result is never overwritten, even by a concurrent run.
    /// Returns the path written.
    /// </summary>
    public static async Task<string> SaveNewResultsAsync(string folder, string baseName, EvalResultsFile results, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(results);
        Directory.CreateDirectory(folder);
        var json = JsonSerializer.Serialize(results, JsonOptions) + "\n";
        for (var attempt = 1; ; attempt++)
        {
            var path = Path.Combine(folder, attempt == 1 ? $"{baseName}.json" : $"{baseName}-{attempt}.json");
            FileStream stream;
            try
            {
                stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (IOException) when (File.Exists(path))
            {
                continue;
            }

            await using (stream.ConfigureAwait(false))
            await using (var writer = new StreamWriter(stream))
            {
                await writer.WriteAsync(json.AsMemory(), ct).ConfigureAwait(false);
            }

            return path;
        }
    }

    public static async Task<EvalResultsFile> LoadResultsAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var results = await JsonSerializer.DeserializeAsync<EvalResultsFile>(stream, JsonOptions, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException($"Empty results file {path}");
        return results.SchemaVersion == EvalResultsFile.CurrentSchemaVersion
            ? results
            : throw new InvalidDataException($"{path} has schema version {results.SchemaVersion}; expected {EvalResultsFile.CurrentSchemaVersion}.");
    }
}
