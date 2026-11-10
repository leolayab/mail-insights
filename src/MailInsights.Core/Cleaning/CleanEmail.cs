namespace MailInsights.Core.Cleaning;

/// <summary>
/// An email ready for rules and models: plain text, URLs reduced to domains, whitespace normalized,
/// card and account numbers masked, and at most <see cref="EmailCleaner.MaxTextLength"/> characters.
/// </summary>
public sealed record CleanEmail(
    string Id,
    EmailAddress From,
    string Subject,
    string Text,
    bool WasTruncated,
    int MaskedCount,
    IReadOnlyList<string> LinkDomains);
