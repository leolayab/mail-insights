using FluentAssertions;
using MailInsights.Core;

namespace MailInsights.Tests.Unit.Core;

public class SensitiveDataMaskerTests
{
    [Theory]
    [InlineData("Card number: 4000 1234 5678 9010", "Card number: **** **** **** 9010")]
    [InlineData("Tarjeta 4111111111111111.", "Tarjeta ************1111.")]
    [InlineData("Account number: 0098-7766-5544", "Account number: ****-****-5544")]
    [InlineData("Cuenta 12345678, gracias", "Cuenta ****5678, gracias")]
    [InlineData("Llámanos al 601 555 1234", "Llámanos al *** *** 1234")]
    [InlineData("(4000-1234-5678-9010)", "(****-****-****-9010)")]
    public void Masks_card_and_account_numbers_keeping_last_four(string input, string expected)
    {
        SensitiveDataMasker.Mask(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("Total: $1.250.000 COP")]
    [InlineData("Total charged: $1,250.00 USD")]
    [InlineData("Saldo: $38.450.900")]
    [InlineData("Cupo de hasta $15000000")]
    [InlineData("Pedido: TM-2026-08812")]
    [InlineData("Order number: EC-55120")]
    [InlineData("Guía: ERS-55102938")]
    [InlineData("Order ID: PG-7781-XQ")]
    [InlineData("Fecha: 2026-09-07 y 14/08/2026")]
    [InlineData("receivedAt 2026-10-30T10:15:00-05:00")]
    [InlineData("tarjeta terminada en 4821")]
    [InlineData("cuenta No. ****7730")]
    [InlineData("1234567 is only seven digits")]
    [InlineData("")]
    public void Leaves_amounts_ids_dates_and_short_numbers_untouched(string input)
    {
        SensitiveDataMasker.Mask(input).Should().Be(input);
    }

    [Fact]
    public void Null_becomes_empty()
    {
        SensitiveDataMasker.Mask(null).Should().BeEmpty();
    }

    [Fact]
    public void Masking_is_idempotent()
    {
        var once = SensitiveDataMasker.Mask("Card 4000 1234 5678 9010, acct 0098-7766-5544");

        SensitiveDataMasker.Mask(once).Should().Be(once);
    }

    [Fact]
    public void Snippet_of_masked_text_never_leaks_a_number_at_the_cutoff()
    {
        var body = new string('a', 190) + " 4000 1234 5678 9010";

        var snippet = Snippet.From(SensitiveDataMasker.Mask(body));

        snippet.Should().NotContainAny("4000", "1234", "5678");
    }
}
