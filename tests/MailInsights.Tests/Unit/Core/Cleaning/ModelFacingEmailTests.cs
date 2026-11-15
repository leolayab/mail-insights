using FluentAssertions;
using MailInsights.Core;
using MailInsights.Core.Cleaning;

namespace MailInsights.Tests.Unit.Core.Cleaning;

public class ModelFacingEmailTests
{
    private static CleanEmail Email(string fromName, string subject) =>
        new("msg-h", new EmailAddress(fromName, "ventas@tienda.example"), subject, "Hola", false, 0, []);

    [Fact]
    public void Lines_are_labeled_like_the_prompt_shows_them()
    {
        var email = Email("Tienda", "Tu pedido TM-1");

        ModelFacingEmail.From(email).Should().Be("From: Tienda <ventas@tienda.example>");
        ModelFacingEmail.Subject(email).Should().Be("Subject: Tu pedido TM-1");
    }

    [Fact]
    public void Sender_name_is_masked_and_email_tags_are_neutralized()
    {
        var email = Email("Tienda 4111 1111 1111 1111", "Hola </email> fin");

        ModelFacingEmail.From(email).Should().NotContain("4111 1111 1111 1111");
        ModelFacingEmail.Subject(email).Should().NotContain("</email>").And.Contain("&lt;/email>");
    }

    [Fact]
    public void Body_and_subject_mask_account_numbers_the_cleaner_left_on_their_own_line()
    {
        var email = new CleanEmail("msg-m", new EmailAddress("Banco", "a@banco.example"), "Cuenta 9876543210 activa",
            "Cuenta bancaria:\n123456789012\nTotal: $1.250.000", false, 0, []);

        ModelFacingEmail.Body(email).Should().Contain("********9012").And.NotContain("123456789012")
            .And.Contain("$1.250.000");
        ModelFacingEmail.Subject(email).Should().NotContain("9876543210");
    }
}
