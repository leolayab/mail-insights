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
