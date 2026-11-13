namespace MailInsights.Core.Extraction;

/// <summary>
/// Statement or account-alert fields extracted from an email. Institution, Type and Period are required by
/// validation; Amount is optional. Type is "statement" or "alert"; Period is "yyyy-MM" or "yyyy-Qn".
/// </summary>
public sealed record StatementData(
    Evidenced<string>? Institution,
    Evidenced<string>? Type,
    Evidenced<string>? Period,
    Evidenced<decimal>? Amount);
