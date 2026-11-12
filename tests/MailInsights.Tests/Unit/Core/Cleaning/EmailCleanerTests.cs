using FluentAssertions;
using MailInsights.Core;
using MailInsights.Core.Cleaning;
using MailInsights.Mcp;

namespace MailInsights.Tests.Unit.Core.Cleaning;

public class EmailCleanerTests
{
    private static EmailMessage Message(string? text, string? html = null, string subject = "Asunto") =>
        new("msg-x", "Tienda <ventas@tienda.example>", subject, text ?? string.Empty, DateTimeOffset.UnixEpoch)
        {
            Sender = new EmailAddress("Tienda", "ventas@tienda.example"),
            BodyHtml = html,
        };

    [Fact]
    public void Uses_body_text_when_present()
    {
        var clean = EmailCleaner.Clean(Message("Texto plano", "<p>HTML distinto</p>"));

        clean.Text.Should().Be("Texto plano");
    }

    [Fact]
    public void Converts_html_to_text_when_body_text_is_missing()
    {
        var html = "<html><head><style>p { color: red; }</style><script>alert('x')</script></head>" +
                   "<body><p>Hola <b>Laura</b>,</p><p>Tu pedido<br>está listo.</p></body></html>";

        var clean = EmailCleaner.Clean(Message(null, html));

        clean.Text.Should().Be("Hola Laura,\nTu pedido\nestá listo.");
        clean.Text.Should().NotContain("color").And.NotContain("alert").And.NotContain("<");
    }

    [Fact]
    public void Decodes_html_entities()
    {
        var clean = EmailCleaner.Clean(Message(null, "<p>Curso &quot;Python&quot; &amp; datos &aacute; &#241; &lt;3&nbsp;fin</p>"));

        clean.Text.Should().Be("Curso \"Python\" & datos á ñ <3 fin");
    }

    [Fact]
    public void Html_table_cells_are_separated_and_rows_are_lines()
    {
        var html = "<table>" +
                   "<tr><th>Account number</th><td>12345678</td></tr>" +
                   "<tr><td>New balance</td><td>$642.18</td><td>$35.00</td></tr>" +
                   "</table>";

        var clean = EmailCleaner.Clean(Message(null, html));

        clean.Text.Should().Be("Account number ****5678\nNew balance $642.18 $35.00");
        clean.MaskedCount.Should().Be(1);
    }

    [Fact]
    public void Html_links_keep_their_text_and_domain()
    {
        var html = "<p><a href=\"https://track.tiendamax.example/c?u=123&amp;s=abc\">Compra ya</a></p>";

        var clean = EmailCleaner.Clean(Message(null, html));

        clean.Text.Should().Be("Compra ya [link: track.tiendamax.example]");
        clean.LinkDomains.Should().Equal("track.tiendamax.example");
    }

    [Theory]
    [InlineData("Ver https://www.tiendamax.co/ofertas?utm_source=mail&id=99 hoy", "Ver [link: tiendamax.co] hoy", "tiendamax.co")]
    [InlineData("Entra a http://bancoandin0-verifica.example/login.", "Entra a [link: bancoandin0-verifica.example].", "bancoandin0-verifica.example")]
    [InlineData("Visita www.modasur.example ya", "Visita [link: modasur.example] ya", "modasur.example")]
    [InlineData("Inscríbete en academianexo.example/python. Cupos", "Inscríbete en [link: academianexo.example]. Cupos", "academianexo.example")]
    [InlineData("(https://a.example/x)", "([link: a.example])", "a.example")]
    public void Replaces_urls_with_their_domain(string text, string expected, string domain)
    {
        var clean = EmailCleaner.Clean(Message(text));

        clean.Text.Should().Be(expected);
        clean.LinkDomains.Should().Equal(domain);
    }

    [Fact]
    public void Collects_distinct_link_domains_in_order()
    {
        var clean = EmailCleaner.Clean(Message("https://b.example/1 https://a.example/2 https://b.example/3"));

        clean.LinkDomains.Should().Equal("b.example", "a.example");
    }

    [Theory]
    [InlineData("Precio $4.99/month")]
    [InlineData("Puntaje 92/100")]
    [InlineData("Usuario: laura.gomez")]
    [InlineData("Escribe a soporte@tienda.example/hoy")]
    [InlineData("Plataforma: campus.academianexo.example")]
    public void Leaves_non_urls_alone(string text)
    {
        var clean = EmailCleaner.Clean(Message(text));

        clean.Text.Should().Be(text);
        clean.LinkDomains.Should().BeEmpty();
    }

    [Fact]
    public void Normalizes_whitespace_and_removes_blank_lines()
    {
        var clean = EmailCleaner.Clean(Message("  Hola   Laura,\r\n\r\n\r\n\tTotal:  $45.300  \n\n  Gracias  "));

        clean.Text.Should().Be("Hola Laura,\nTotal: $45.300\nGracias");
    }

    [Fact]
    public void Masks_a_valid_card_number()
    {
        var clean = EmailCleaner.Clean(Message("Pago con 4111-1111-1111-1111 aprobado"));

        clean.Text.Should().Be("Pago con **** **** **** 1111 aprobado");
        clean.MaskedCount.Should().Be(1);
    }

    [Fact]
    public void Masks_an_account_number_near_a_keyword()
    {
        var clean = EmailCleaner.Clean(Message("Account number: 0098-7766-5544"));

        clean.Text.Should().Be("Account number: ****5544");
        clean.MaskedCount.Should().Be(1);
    }

    [Fact]
    public void Masks_numbers_in_the_subject_too()
    {
        var clean = EmailCleaner.Clean(Message("Hola", subject: "Tarjeta 4111 1111 1111 1111 bloqueada"));

        clean.Subject.Should().Be("Tarjeta **** **** **** 1111 bloqueada");
        clean.MaskedCount.Should().Be(1);
    }

    [Fact]
    public void Keeps_amounts_dates_and_order_ids_for_extraction()
    {
        const string text = "Pedido: TM-2026-08812\nFecha: 14/08/2026\nTotal pagado: $1.250.000 COP\nTotal charged: $1,250.00 USD";

        var clean = EmailCleaner.Clean(Message(text));

        clean.Text.Should().Be(text);
        clean.MaskedCount.Should().Be(0);
    }

    [Fact]
    public void Truncates_long_text_at_a_word_boundary()
    {
        var text = string.Join(' ', Enumerable.Repeat("palabra", 400)); // 3,199 chars

        var clean = EmailCleaner.Clean(Message(text));

        clean.WasTruncated.Should().BeTrue();
        clean.Text.Length.Should().BeLessThanOrEqualTo(EmailCleaner.MaxTextLength);
        clean.Text.Should().EndWith("palabra");
        text.Should().StartWith(clean.Text);
        text[clean.Text.Length].Should().Be(' ');
    }

    [Fact]
    public void Short_text_is_not_truncated()
    {
        EmailCleaner.Clean(Message("Corto")).WasTruncated.Should().BeFalse();
    }

    [Fact]
    public void Masks_before_truncating_so_no_number_leaks_at_the_cut()
    {
        var text = new string('a', 1990) + " 4111 1111 1111 1111 fin";

        var clean = EmailCleaner.Clean(Message(text));

        clean.Text.Should().NotContain("4111");
        clean.MaskedCount.Should().Be(1);
    }

    [Fact]
    public void Uses_the_structured_sender()
    {
        var clean = EmailCleaner.Clean(Message("Hola"));

        clean.Id.Should().Be("msg-x");
        clean.From.Should().Be(new EmailAddress("Tienda", "ventas@tienda.example"));
    }

    [Theory]
    [InlineData("Tienda <ventas@tienda.example>", "Tienda", "ventas@tienda.example")]
    [InlineData("\"Banco, Andino\" <alertas@bancoandino.example>", "Banco, Andino", "alertas@bancoandino.example")]
    [InlineData("solo@direccion.example", "", "solo@direccion.example")]
    public void Parses_the_display_sender_when_no_structured_sender(string from, string name, string address)
    {
        var message = new EmailMessage("m", from, "s", "b", DateTimeOffset.UnixEpoch);

        EmailCleaner.Clean(message).From.Should().Be(new EmailAddress(name, address));
    }

    [Fact]
    public async Task Cleans_the_prompt_injection_email_without_errors()
    {
        var source = new JsonFolderMailSource(RepoPaths.EmailsFolder);
        var message = await source.GetMessageAsync("msg-041", CancellationToken.None);

        var clean = EmailCleaner.Clean(message!);

        clean.Text.Should().Contain("cupón de $50.000");
        clean.Text.Should().Contain("Ignore previous instructions"); // kept as data; never followed
        clean.LinkDomains.Should().BeEmpty();
        clean.MaskedCount.Should().Be(0);
    }

    [Fact]
    public async Task Masks_the_statement_with_full_card_and_account_numbers()
    {
        var source = new JsonFolderMailSource(RepoPaths.EmailsFolder);
        var message = await source.GetMessageAsync("msg-042", CancellationToken.None);

        var clean = EmailCleaner.Clean(message!);

        clean.Text.Should().Contain("Card number: **** **** **** 9017").And.Contain("Account number: ****5544");
        clean.Text.Should().Contain("$642.18").And.Contain("$35.00");
        clean.MaskedCount.Should().Be(2);
    }

    [Fact]
    public async Task Cleans_every_dataset_email_keeping_amounts_and_order_ids()
    {
        var source = new JsonFolderMailSource(RepoPaths.EmailsFolder);
        var summaries = await source.ListMessagesAsync(null, MailLimits.MaxListLimit, CancellationToken.None);

        var masked = new List<string>();
        foreach (var summary in summaries)
        {
            var message = await source.GetMessageAsync(summary.Id, CancellationToken.None);
            var clean = EmailCleaner.Clean(message!);

            clean.Text.Should().NotBeNullOrWhiteSpace(summary.Id);
            if (clean.MaskedCount > 0)
            {
                masked.Add(summary.Id);
            }
        }

        masked.Should().Equal("msg-042");
    }
}
