namespace MailInsights.Core.Extraction;

/// <summary>
/// A value returned by a model together with the literal text it was read from.
/// The evidence is checked by <see cref="Validation.EvidenceValidator"/>; the value is never trusted on its own.
/// </summary>
public sealed record Evidenced<T>(T Value, string Evidence);
