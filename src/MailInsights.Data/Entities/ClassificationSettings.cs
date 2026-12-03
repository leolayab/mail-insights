using MailInsights.Core.Rules;

namespace MailInsights.Data.Entities;

/// <summary>One-row table (Id = 1): when the rules may decide without the model.</summary>
public sealed class ClassificationSettings
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    public double MinConfidence { get; set; } = RuleSettings.Default.MinConfidence;

    public double MinMargin { get; set; } = RuleSettings.Default.MinMargin;

    public double MinEvidence { get; set; } = RuleSettings.Default.MinEvidence;

    /// <summary>UTC; null until first changed.</summary>
    public DateTime? UpdatedAt { get; set; }

    public RuleSettings ToSettings() => new(MinConfidence, MinMargin, MinEvidence);
}
