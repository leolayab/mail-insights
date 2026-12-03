using FluentAssertions;
using MailInsights.Core.Rules;

namespace MailInsights.Tests.Unit.Core.Rules;

public class RuleValueValidatorTests
{
    [Theory]
    [InlineData(RuleType.SenderDomain, "  Tienda.Example ", "tienda.example")]
    [InlineData(RuleType.SenderDomain, "@mail.tienda.example", "mail.tienda.example")]
    [InlineData(RuleType.SenderAddress, " Ventas@Tienda.Example ", "ventas@tienda.example")]
    [InlineData(RuleType.SubjectContains, "  confirmación   de pedido ", "confirmación de pedido")]
    [InlineData(RuleType.BodyContains, "total pagado", "total pagado")]
    [InlineData(RuleType.SubjectRegex, @"^pedido\s+\d+$", @"^pedido\s+\d+$")]
    public void Valid_values_are_normalized(RuleType type, string value, string expected)
    {
        RuleValueValidator.Validate(type, value, out var normalized).Should().BeNull();
        normalized.Should().Be(expected);
    }

    [Theory]
    [InlineData(RuleType.SenderDomain, "")]
    [InlineData(RuleType.SenderDomain, "tienda")]
    [InlineData(RuleType.SenderDomain, "ventas@tienda.example")]
    [InlineData(RuleType.SenderDomain, "tienda..example")]
    [InlineData(RuleType.SenderAddress, "tienda.example")]
    [InlineData(RuleType.SenderAddress, "a@b@c.example")]
    [InlineData(RuleType.SubjectContains, "   ")]
    [InlineData(RuleType.BodyContains, "!!!")]
    [InlineData(RuleType.SubjectRegex, "(unclosed")]
    [InlineData(RuleType.SubjectRegex, "[z-a]")]
    public void Invalid_values_are_rejected_with_a_message(RuleType type, string value)
    {
        RuleValueValidator.Validate(type, value, out _).Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Invalid_regex_message_explains_the_pattern_error()
    {
        RuleValueValidator.Validate(RuleType.SubjectRegex, "(unclosed", out _).Should().StartWith("Invalid regular expression");
    }

    [Fact]
    public void Values_are_limited_in_length()
    {
        RuleValueValidator.Validate(RuleType.BodyContains, new string('a', RuleValueValidator.MaxLength + 1), out _).Should().NotBeNull();
    }

    [Theory]
    [InlineData(0.0, false)]
    [InlineData(-1.0, false)]
    [InlineData(double.NaN, false)]
    [InlineData(101.0, false)]
    [InlineData(0.1, true)]
    [InlineData(100.0, true)]
    public void Weight_must_be_positive_and_bounded(double weight, bool valid)
    {
        (RuleValueValidator.ValidateWeight(weight) is null).Should().Be(valid);
    }

    [Theory]
    [InlineData(0.85, 0.2, 3.0, true)]
    [InlineData(0.5, 0.5, 3.0, false)]
    [InlineData(1.1, 0.2, 3.0, false)]
    [InlineData(0.85, 0.0, 3.0, false)]
    [InlineData(0.85, 0.2, 0.0, false)]
    public void Settings_are_validated(double minConfidence, double minMargin, double minEvidence, bool valid)
    {
        (new RuleSettings(minConfidence, minMargin, minEvidence).Validate().Count == 0).Should().Be(valid);
    }
}
