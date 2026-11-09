namespace MailInsights.Core;

public sealed record EmailAddress(string Name, string Address)
{
    public override string ToString() =>
        string.IsNullOrWhiteSpace(Name) ? Address : $"{Name} <{Address}>";
}
