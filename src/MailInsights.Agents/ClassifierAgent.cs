using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailInsights.Core.Categories;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Extraction;
using MailInsights.Core.Rules;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace MailInsights.Agents;

/// <summary>
/// Classifier agent (small model): temperature 0, JSON schema output <see cref="ClassificationResult"/>. The
/// instructions and the schema are built from the ACTIVE categories: categoryId is restricted to their ids (an enum
/// built at runtime). The pipeline still checks the answer, because a schema is a request, not a guarantee.
/// </summary>
public sealed class ClassifierAgent
{
    public const string Name = "classifier";

    private readonly AIAgent _agent;
    private readonly ResilientAgentCall _call;
    private readonly AgentRunOptions _runOptions;

    /// <param name="categories">The active categories, snapshotted for this agent's lifetime (one run).</param>
    /// <param name="enableSensitiveTelemetry">Prompts and responses in spans; must stay false with real email.</param>
    public ClassifierAgent(
        IChatClient chatClient,
        LlmOptions options,
        CategorySet categories,
        ILoggerFactory? loggerFactory = null,
        TimeProvider? timeProvider = null,
        bool enableSensitiveTelemetry = false)
    {
        ArgumentNullException.ThrowIfNull(chatClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(categories);
        _agent = AgentSetup.Build(
            chatClient,
            Name,
            AgentInstructions.Classifier(categories),
            options,
            options.ClassifierDeployment,
            enableSensitiveTelemetry,
            loggerFactory,
            PromptHash.PipelineVersion(categories));
        _runOptions = new ChatClientAgentRunOptions(new ChatOptions
        {
            ResponseFormat = ChatResponseFormat.ForJsonSchema(
                Schema(categories),
                schemaName: nameof(ClassificationResult),
                schemaDescription: "The category of one email."),
        });
        _call = new ResilientAgentCall(options, loggerFactory?.CreateLogger<ClassifierAgent>(), timeProvider);
    }

    public Task<AgentOutcome<ClassificationResult>> ClassifyAsync(
        CleanEmail email,
        RuleResult rules,
        TrustedSender? sender,
        CancellationToken ct)
    {
        var prompt = AgentPrompts.Classifier(email, rules, sender);
        return _call.RunAsync(
            email.Id,
            Name,
            async token =>
            {
                var response = await _agent.RunAsync(prompt, session: null, _runOptions, token).ConfigureAwait(false);
                return new AgentResponse<ClassificationResult>(response, AgentJson.Options);
            },
            IsWellFormed,
            ct);
    }

    /// <summary>
    /// The JSON schema generated for <see cref="ClassificationResult"/>, with categoryId restricted to the active ids
    /// (as strings, which every provider's structured output supports).
    /// </summary>
    public static JsonElement Schema(CategorySet categories)
    {
        ArgumentNullException.ThrowIfNull(categories);
        var schema = AIJsonUtilities.CreateJsonSchema(typeof(ClassificationResult), serializerOptions: AgentJson.Options);
        var node = JsonNode.Parse(schema.GetRawText())!.AsObject();
        var properties = node["properties"]!.AsObject();
        var ids = new JsonArray(categories.Active.Select(c => (JsonNode)JsonValue.Create(c.Id.ToString(CultureInfo.InvariantCulture))).ToArray());
        properties["categoryId"] = new JsonObject
        {
            ["type"] = "string",
            ["enum"] = ids,
            ["description"] = "The id of the category, exactly as listed in CATEGORIES.",
        };
        return JsonSerializer.SerializeToElement(node);
    }

    /// <summary>
    /// Out-of-range confidence is invalid, not something to clamp. An unknown category id is NOT a parse error: the
    /// pipeline turns it into Other with review (UnknownCategory), so it is never retried into a guess.
    /// </summary>
    private static bool IsWellFormed(ClassificationResult r) =>
        r.CategoryId is not null && r.Confidence is >= 0 and <= 1 && !double.IsNaN(r.Confidence) && r.Reason is not null;
}
