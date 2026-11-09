using System.Text;
using FluentAssertions;
using MailInsights.Core;

namespace MailInsights.Tests.Unit.Core;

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

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static void ShouldBeWellFormed(string text) =>
        FluentActions.Invoking(() => StrictUtf8.GetBytes(text)).Should().NotThrow("snippets must not contain half a character");

    // 198 letters + 🔥 (2 UTF-16 units): a naive cut at 199 keeps only the first half of the emoji.
    [Theory]
    [InlineData(198, "\U0001F525", 198)]                          // 🔥 would end at 200: dropped whole
    [InlineData(197, "\U0001F525", 199)]                          // 🔥 ends at 199: kept whole
    [InlineData(196, "\U0001F44D\U0001F3FD", 196)]                // 👍🏽 emoji + skin tone
    [InlineData(195, "\U0001F468\u200D\U0001F469\u200D\U0001F467", 195)] // 👨‍👩‍👧 joined family
    [InlineData(198, "e\u0301", 198)]                             // e + combining accent
    public void Truncation_never_splits_a_visible_character(int prefix, string character, int keptLength)
    {
        var text = new string('a', prefix) + character + " more text after the cut";

        var snippet = Snippet.From(text);

        ShouldBeWellFormed(snippet);
        snippet.Length.Should().BeLessThanOrEqualTo(200);
        snippet.Should().EndWith("…");
        var kept = snippet[..^1];
        kept.Should().HaveLength(keptLength);
        (kept.Length == prefix ? kept : kept[prefix..]).Should().BeOneOf(new string('a', prefix), character);
    }

    [Fact]
    public void Short_text_with_emoji_is_unchanged()
    {
        const string text = "Hola \U0001F525 \U0001F468\u200D\U0001F469\u200D\U0001F467 cafe\u0301";

        Snippet.From(text).Should().Be(text);
    }

    [Fact]
    public void Dataset_snippets_are_well_formed()
    {
        foreach (var file in Directory.EnumerateFiles(RepoPaths.EmailsFolder, "*.json"))
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            ShouldBeWellFormed(Snippet.From(doc.RootElement.GetProperty("bodyText").GetString()));
        }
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
