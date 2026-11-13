namespace MailInsights.Core.Extraction;

/// <summary>The classifier agent's answer. Confidence is 0..1; InjectionDetected flags instructions aimed at the model.</summary>
public sealed record ClassificationResult(
    EmailCategory Category,
    double Confidence,
    string Reason,
    bool InjectionDetected);
