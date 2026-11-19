using System.Text.Json;

namespace MailInsights.Tests.Support;

/// <summary>Writes minimal {id}.json email files for tests.</summary>
internal static class TestEmails
{
    public static void Write(
        string folder,
        string id,
        DateTimeOffset receivedAt,
        string body = "Hello",
        string? subject = null,
        string? fromAddress = null)
    {
        var json = JsonSerializer.Serialize(new
        {
            id,
            from = new { name = "Sender " + id, address = fromAddress ?? id + "@sender.example" },
            to = new[] { new { name = "Me", address = "me@correo.example" } },
            subject = subject ?? "Subject " + id,
            receivedAt = receivedAt.ToString("O"),
            bodyText = body,
            bodyHtml = "<p>" + body + "</p>",
            attachments = new[] { id + ".pdf" },
        });
        File.WriteAllText(Path.Combine(folder, id + ".json"), json);
    }
}
