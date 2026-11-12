using FluentAssertions;
using MailInsights.Core.Cleaning;

namespace MailInsights.Tests.Unit.Core.Cleaning;

public class NumberMaskerTests
{
    [Theory]
    [InlineData("Card number: 4000 1234 5678 9017", "Card number: **** **** **** 9017")]
    [InlineData("Pago 4111111111111111.", "Pago **** **** **** 1111.")]
    [InlineData("(4111-1111-1111-1111)", "(**** **** **** 1111)")]
    [InlineData("Amex 378282246310005 ok", "Amex **** **** **** 0005 ok")]
    [InlineData("Visa13 4222222222222 ok", "Visa13 **** **** **** 2222 ok")]
    public void Masks_luhn_valid_card_numbers(string input, string expected)
    {
        var (text, count) = NumberMasker.Mask(input);

        text.Should().Be(expected);
        count.Should().Be(1);
    }

    [Theory]
    [InlineData("Pago con 4111 1111 1111 1111 123", "Pago con **** **** **** 1111 123")]
    [InlineData("Pago con 4111111111111111 123", "Pago con **** **** **** 1111 123")]
    [InlineData("Ref 1234 4111 1111 1111 1111", "Ref 1234 **** **** **** 1111")]
    [InlineData("Tarjeta 4111-1111-1111-1111-2026 ok", "Tarjeta **** **** **** 1111-2026 ok")]
    public void Masks_a_card_next_to_another_number_in_the_same_digit_run(string input, string expected)
    {
        var (text, count) = NumberMasker.Mask(input);

        text.Should().Be(expected);
        count.Should().Be(1);
    }

    [Fact]
    public void Masks_two_adjacent_cards_separately()
    {
        var (text, count) = NumberMasker.Mask("Cards 4111 1111 1111 1111 4000 1234 5678 9017");

        text.Should().Be("Cards **** **** **** 1111 **** **** **** 9017");
        count.Should().Be(2);
    }

    [Theory]
    [InlineData("Referencia 1234 5678 9012 3456 7890 del envío")]
    [InlineData("Referencia 1234 5678 9012 3456 del envío")]
    [InlineData("Código 4000123456789010")]
    public void Does_not_mask_a_non_luhn_number_without_keywords(string input)
    {
        NumberMasker.Mask(input).Should().Be((input, 0));
    }

    [Theory]
    [InlineData("Account number: 0098-7766-5544", "Account number: ****5544")]
    [InlineData("Cuenta 12345678, gracias", "Cuenta ****5678, gracias")]
    [InlineData("No. de cuenta: 001234567890", "No. de cuenta: ****7890")]
    [InlineData("tu cta de ahorros número 4455 6677 8899", "tu cta de ahorros número ****8899")]
    [InlineData("acct #12345678901234567890", "acct #****7890")]
    [InlineData("Card number: 4000 1234 5678 9010", "Card number: ****9010")]
    [InlineData("TARJETA: 1234567812345678", "TARJETA: ****5678")]
    public void Masks_account_numbers_near_keywords(string input, string expected)
    {
        var (text, count) = NumberMasker.Mask(input);

        text.Should().Be(expected);
        count.Should().Be(1);
    }

    [Theory]
    [InlineData("Cuenta 1234567 corta")]                                     // 7 digits
    [InlineData("Saldo de la cuenta: $4.385.200")]                           // amount
    [InlineData("cuenta ................................ 12345678")]        // keyword too far
    [InlineData("tarjeta terminada en 4821")]
    [InlineData("cuenta de ahorros No. ****7730")]
    [InlineData("Pago de tu cuenta vence 2026-10-20")]
    public void Leaves_short_far_or_non_account_numbers_alone(string input)
    {
        NumberMasker.Mask(input).Should().Be((input, 0));
    }

    [Theory]
    [InlineData("Total: $1.250.000 COP")]
    [InlineData("Total charged: $1,250.00 USD")]
    [InlineData("COP 89.900")]
    [InlineData("Cupo de hasta $15000000000000")]
    [InlineData("Saldo total: $1.702.300")]
    [InlineData("Pedido: TM-2026-08812")]
    [InlineData("Order number: EC-55120")]
    [InlineData("Order GB-1029384 has been placed")]
    [InlineData("Guía: ERS-55102938")]
    [InlineData("Reserva VH-K8M2QP")]
    [InlineData("Fecha: 2026-09-07 y 14/08/2026")]
    [InlineData("receivedAt 2026-10-30T10:15:00-05:00")]
    [InlineData("")]
    public void Never_masks_amounts_dates_or_order_ids(string input)
    {
        NumberMasker.Mask(input).Should().Be((input, 0));
    }

    [Theory]
    [InlineData("Saldo de la cuenta: $ 12345678")]
    [InlineData("Saldo de la cuenta: COP 12345678")]
    [InlineData("Saldo de la cuenta: cop 12345678")]
    [InlineData("Account balance: USD 12345678")]
    [InlineData("Account balance: US$ 12345678")]
    [InlineData("Saldo de la cuenta: € 12345678")]
    [InlineData("Saldo de la cuenta: 12345678 COP")]
    [InlineData("Saldo de la cuenta: 12345678 pesos")]
    [InlineData("Total en la tarjeta: COP 4111111111111111")]
    public void Never_masks_amounts_with_spaced_symbols_or_currency_codes(string input)
    {
        NumberMasker.Mask(input).Should().Be((input, 0));
    }

    [Theory]
    [InlineData("Cuenta en USD No. 12345678", "Cuenta en USD No. ****5678")]
    [InlineData("Cuenta COPIA 12345678", "Cuenta COPIA ****5678")]
    public void Currency_words_elsewhere_do_not_stop_account_masking(string input, string expected)
    {
        NumberMasker.Mask(input).Should().Be((expected, 1));
    }

    [Fact]
    public void Counts_every_masked_number()
    {
        var (text, count) = NumberMasker.Mask("Card 4111 1111 1111 1111, account 0098-7766-5544");

        text.Should().Be("Card **** **** **** 1111, account ****5544");
        count.Should().Be(2);
    }

    [Fact]
    public void Masking_is_idempotent()
    {
        var (once, _) = NumberMasker.Mask("Card 4111 1111 1111 1111, account 0098-7766-5544");

        NumberMasker.Mask(once).Should().Be((once, 0));
    }

    [Theory]
    [InlineData("4111111111111111", true)]
    [InlineData("4000123456789017", true)]
    [InlineData("4000123456789010", false)]
    [InlineData("378282246310005", true)]
    public void Luhn_check(string digits, bool valid)
    {
        NumberMasker.PassesLuhn(digits).Should().Be(valid);
    }
}
