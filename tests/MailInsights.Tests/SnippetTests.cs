using FluentAssertions;
using MailInsights.Core;

namespace MailInsights.Tests;

public class SnippetTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("   \n ", "")]
    [InlineData("  Hola\n\n  mundo  ", "Hola mundo")]
    public void Collapses_whitespace(string? input, string expected)
    {
        Snippet.From(input).Should().Be(expected);
    }

    [Fact]
    public void Text_of_exactly_max_length_is_not_truncated()
    {
        var text = new string('a', 200);

        Snippet.From(text).Should().Be(text);
    }

    [Fact]
    public void Longer_text_is_truncated_to_max_length_with_ellipsis()
    {
        var snippet = Snippet.From(new string('a', 500));

        snippet.Should().HaveLength(200).And.EndWith("…");
    }

    [Fact]
    public void Email_message_keeps_its_positional_constructor()
    {
        var message = new EmailMessage("1", "a@b.example", "s", "body", DateTimeOffset.UnixEpoch);

        message.Sender.Should().BeNull();
        message.To.Should().BeEmpty();
        message.Attachments.Should().BeEmpty();
        message.BodyHtml.Should().BeNull();
    }
}
