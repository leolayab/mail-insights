using FluentAssertions;
using MailInsights.Core;

namespace MailInsights.Tests.Unit.Core;

public class EmailCategoryTests
{
    [Fact]
    public void EmailCategory_has_five_values()
    {
        Enum.GetValues<EmailCategory>().Should().HaveCount(5);
    }
}
