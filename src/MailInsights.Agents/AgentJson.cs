using System.Text.Json;
using System.Text.Json.Serialization;

namespace MailInsights.Agents;

/// <summary>
/// JSON contract with the models: camelCase, enums as their exact names, no integer enums, and every constructor
/// parameter required. A missing field (e.g. no "category") is a parse error, never a silent default like
/// Advertising; nullable fields still accept an explicit null.
/// </summary>
public static class AgentJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
            RespectRequiredConstructorParameters = true,
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
