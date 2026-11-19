namespace MailInsights.Core;

/// <summary>
/// Converts amounts to and from minor units (long) for storage and sums. Only COP and USD are supported; both use
/// the ISO 4217 exponent 2. Display rules (COP without decimals) belong to the UI, not to storage.
/// </summary>
public static class MoneyUnits
{
    public const string Cop = "COP";
    public const string Usd = "USD";

    public static IReadOnlyList<string> Currencies { get; } = [Cop, Usd];

    private const int Exponent = 2;
    private const decimal Factor = 100m;

    /// <summary>Largest amount (major units) whose minor units fit in a long.</summary>
    private static readonly decimal MaxMajorAmount = (decimal)long.MaxValue / Factor;

    /// <summary>"COP" or "USD" (trimmed, any case), otherwise null.</summary>
    public static string? NormalizeCurrency(string? currency)
    {
        var upper = currency?.Trim().ToUpperInvariant();
        return upper is Cop or Usd ? upper : null;
    }

    /// <summary>False for an unknown currency, a negative amount or more than two decimals.</summary>
    public static bool TryToMinor(decimal amount, string? currency, out long minor)
    {
        minor = 0;
        if (NormalizeCurrency(currency) is null || amount < 0)
        {
            return false;
        }

        // Check the range before multiplying: amount * 100 can overflow decimal itself.
        if (amount > MaxMajorAmount)
        {
            return false;
        }

        var scaled = amount * Factor;
        if (scaled != decimal.Truncate(scaled) || scaled > long.MaxValue)
        {
            return false;
        }

        minor = (long)scaled;
        return true;
    }

    public static decimal FromMinor(long minor, string currency)
    {
        if (NormalizeCurrency(currency) is null)
        {
            throw new ArgumentException($"Unsupported currency '{currency}'.", nameof(currency));
        }

        return decimal.Divide(minor, Factor);
    }

    /// <summary>Digits after the decimal point in minor units (2 for COP and USD).</summary>
    public static int ExponentOf(string currency) =>
        NormalizeCurrency(currency) is null ? throw new ArgumentException($"Unsupported currency '{currency}'.", nameof(currency)) : Exponent;
}
