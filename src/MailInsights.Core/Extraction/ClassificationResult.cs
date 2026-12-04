namespace MailInsights.Core.Extraction;

/// <summary>
/// The classifier agent's answer. <see cref="CategoryId"/> is the id as the model wrote it (an active category id as
/// text); the pipeline resolves it and sends anything unknown or inactive to Other with review. Confidence is 0..1;
/// InjectionDetected flags instructions aimed at the model.
/// </summary>
public sealed record ClassificationResult(
    string CategoryId,
    double Confidence,
    string Reason,
    bool InjectionDetected);
