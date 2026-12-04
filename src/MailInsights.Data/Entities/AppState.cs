namespace MailInsights.Data.Entities;

/// <summary>How the user chose to start their categories on first use.</summary>
public enum CategorySetupChoice
{
    Empty,
    Template,
}

/// <summary>One-row table (Id = 1) with app-wide state that is not configuration.</summary>
public sealed class AppState
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    /// <summary>Null until the user picks "Start empty" or "Start from template".</summary>
    public CategorySetupChoice? CategorySetupChoice { get; set; }

    /// <summary>UTC.</summary>
    public DateTime? CategorySetupAt { get; set; }
}
