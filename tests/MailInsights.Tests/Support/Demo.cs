using System.Globalization;

namespace MailInsights.Tests.Support;

/// <summary>Helpers for the FICTIONAL demo category set in tests.</summary>
internal static class Demo
{
    /// <summary>A category id as the classifier model writes it ("4").</summary>
    public static string Text(int categoryId) => categoryId.ToString(CultureInfo.InvariantCulture);

    /// <summary>The demo category id for a name ("Purchases" -> 4).</summary>
    public static int Id(string name) => MailInsights.Core.Categories.DemoCategories.Set.FindByName(name)!.Id;
}
