namespace MailInsights.Agents;

/// <summary>
/// Configuration section "Evals:Pricing": price per 1M tokens for each model or deployment name. Nothing is
/// hard-coded; a model without a price shows its cost as n/a.
/// </summary>
public sealed class PricingOptions
{
    public const string SectionName = "Evals:Pricing";

    public string Currency { get; set; } = "USD";

    public Dictionary<string, ModelPrice> Models { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Estimated cost of the tokens for <paramref name="model"/>, rounded to 6 decimals; null when it has no price.</summary>
    public decimal? CostOf(string? model, long inputTokens, long outputTokens) =>
        model is not null && Models.TryGetValue(model, out var price)
            ? Math.Round((inputTokens * price.InputPerMillion + outputTokens * price.OutputPerMillion) / 1_000_000m, 6)
            : null;
}

public sealed class ModelPrice
{
    public decimal InputPerMillion { get; set; }

    public decimal OutputPerMillion { get; set; }
}
