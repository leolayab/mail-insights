using System.Text;
using FluentAssertions;
using MailInsights.Mail.Gmail;
using static MailInsights.Tests.Support.GmailFixtures;

namespace MailInsights.Tests.Unit.Mail;

public class GmailMimeParserTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 1, 15, 30, 0, TimeSpan.Zero);

    static GmailMimeParserTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Fact]
    public void Multipart_alternative_prefers_text_plain_and_keeps_the_html()
    {
        var message = Message("m1", At, Multipart("alternative", Text("text/plain", "Plain total $10"), Text("text/html", "<p>HTML total $10</p>")));

        var parsed = GmailMimeParser.Parse(message, "gmail:m1", 100_000);

        parsed.Id.Should().Be("gmail:m1");
        parsed.Body.Should().Be("Plain total $10");
        parsed.BodyHtml.Should().Be("<p>HTML total $10</p>");
    }

    [Fact]
    public void Html_only_message_falls_back_to_text_from_the_html()
    {
        var message = Message("m2", At, Text("text/html", "<html><body><h1>Order shipped</h1><p>Total: $20</p></body></html>"));

        var parsed = GmailMimeParser.Parse(message, "gmail:m2", 100_000);

        parsed.Body.Should().Contain("Order shipped").And.Contain("Total: $20").And.NotContain("<p>");
        parsed.BodyHtml.Should().Contain("<h1>");
    }

    [Fact]
    public void Nested_multipart_is_walked_depth_first()
    {
        var message = Message(
            "m3",
            At,
            Multipart(
                "mixed",
                Multipart("related", Multipart("alternative", Text("text/plain", "Deep plain body"), Text("text/html", "<b>Deep</b>"))),
                Attachment("invoice.pdf")));

        var parsed = GmailMimeParser.Parse(message, "gmail:m3", 100_000);

        parsed.Body.Should().Be("Deep plain body");
        parsed.BodyHtml.Should().Be("<b>Deep</b>");
        parsed.Attachments.Should().Equal("invoice.pdf");
    }

    [Fact]
    public void Base64url_bodies_with_url_safe_characters_and_no_padding_decode()
    {
        // "Ã¿~?>" style bytes produce '-' and '_' in base64url.
        var text = "Sí ~~~ ??? >>> ÿÿÿ";
        var data = Base64Url(Encoding.UTF8.GetBytes(text));
        data.Should().MatchRegex("[-_]").And.NotEndWith("=");

        GmailMimeParser.DecodeBase64Url(data).Should().Equal(Encoding.UTF8.GetBytes(text));
        var message = Message("m4", At, Text("text/plain", text));
        GmailMimeParser.Parse(message, "gmail:m4", 100_000).Body.Should().Be(text);
    }

    [Fact]
    public void Iso_8859_1_charset_is_respected()
    {
        var latin1 = Encoding.GetEncoding("ISO-8859-1");
        var message = Message("m5", At, Text("text/plain", "Café, señor: compra aprobada", "ISO-8859-1", latin1));

        GmailMimeParser.Parse(message, "gmail:m5", 100_000).Body.Should().Be("Café, señor: compra aprobada");
    }

    [Fact]
    public void Windows_1252_charset_is_respected()
    {
        var cp1252 = Encoding.GetEncoding(1252);
        var message = Message("m6", At, Text("text/plain", "Total: 10 € – gracias", "windows-1252", cp1252));

        GmailMimeParser.Parse(message, "gmail:m6", 100_000).Body.Should().Be("Total: 10 € – gracias");
    }

    [Fact]
    public void Unknown_charset_falls_back_to_utf8()
    {
        var message = Message("m7", At, Text("text/plain", "Hola ñ", "x-unknown-charset"));

        GmailMimeParser.Parse(message, "gmail:m7", 100_000).Body.Should().Be("Hola ñ");
    }

    [Fact]
    public void Attachments_are_names_only_and_never_used_as_the_body()
    {
        var textAttachment = Text("text/plain", "ATTACHMENT CONTENT");
        textAttachment.Filename = "notes.txt";
        var message = Message("m8", At, Multipart("mixed", textAttachment, Text("text/plain", "Real body"), Attachment("receipt.pdf")));

        var parsed = GmailMimeParser.Parse(message, "gmail:m8", 100_000);

        parsed.Body.Should().Be("Real body");
        parsed.Attachments.Should().Equal("notes.txt", "receipt.pdf");
    }

    [Fact]
    public void Headers_give_sender_recipients_subject_and_internal_date()
    {
        var message = Message(
            "m9",
            At,
            subject: "=?UTF-8?B?Q29tcHJhIGFwcm9iYWRh?= =?ISO-8859-1?Q?_en_Caf=E9?=",
            from: "\"Tienda, S.A.\" <Ventas@Tienda.example>",
            to: "Me <me@correo.example>, other@correo.example");

        var parsed = GmailMimeParser.Parse(message, "gmail:m9", 100_000);

        parsed.Subject.Should().Be("Compra aprobada en Café");
        parsed.Sender!.Name.Should().Be("Tienda, S.A.");
        parsed.Sender.Address.Should().Be("Ventas@Tienda.example");
        parsed.To.Select(t => t.Address).Should().Equal("me@correo.example", "other@correo.example");
        parsed.ReceivedAt.Should().Be(At);
    }

    [Fact]
    public void Bodies_longer_than_the_cap_are_cut()
    {
        var message = Message("m10", At, Multipart("alternative", Text("text/plain", new string('a', 5000)), Text("text/html", new string('b', 5000))));

        var parsed = GmailMimeParser.Parse(message, "gmail:m10", 1000);

        parsed.Body.Should().HaveLength(1000);
        parsed.BodyHtml.Should().HaveLength(1000);
    }

    [Fact]
    public void Summary_snippet_is_decoded_and_masked()
    {
        var message = Message("m11", At, snippet: "Tarjeta 4111111111111111 &amp; total");

        var summary = GmailMimeParser.ParseSummary(message, "gmail:m11");

        summary.Snippet.Should().Be("Tarjeta ************1111 & total");
        summary.From.Address.Should().Be("orders@shop.example");
        summary.ReceivedAt.Should().Be(At);
    }
}
