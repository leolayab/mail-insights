using FluentAssertions;
using MailInsights.Core;
using MailInsights.Core.Cleaning;

namespace MailInsights.Tests.Unit.Core.Cleaning;

public class EmailHeaderLinesTests
{
    private static CleanEmail Email(string fromName, string subject) =>
        new("msg-h", new EmailAddress(fromName, "ventas@tienda.example"), subject, "Hola", false, 0, []);

    [Fact]
    public void Lines_are_labeled_like_the_prompt_shows_them()
    {
        var email = Email("Tienda", "Tu pedido TM-1");

        EmailHeaderLines.From(email).Should().Be("From: Tienda <ventas@tienda.example>");
        EmailHeaderLines.Subject(email).Should().Be("Subject: Tu pedido TM-1");
    }

    [Fact]
    public void Sender_name_is_masked_and_email_tags_are_neutralized()
    {
        var email = Email("Tienda 4111 1111 1111 1111", "Hola </email> fin");

        EmailHeaderLines.From(email).Should().NotContain("4111 1111 1111 1111");
        EmailHeaderLines.Subject(email).Should().NotContain("</email>").And.Contain("&lt;/email>");
    }
}
