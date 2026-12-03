namespace MailInsights.Core.Categories;

/// <summary>Which extractor runs for emails in a category. It replaces any check on category names.</summary>
public enum ExtractionType
{
    /// <summary>No extraction: the category is only counted.</summary>
    None,

    /// <summary>Purchase data (merchant, total, currency, date, order id).</summary>
    Purchase,

    /// <summary>Account statement or account alert data. Also gates rules: needs a trusted bank sender.</summary>
    Statement,
}
