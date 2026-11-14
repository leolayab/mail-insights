using FluentAssertions;
using MailInsights.Core;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Extraction;
using MailInsights.Core.Validation;

namespace MailInsights.Tests.Unit.Core.Validation;

public class EvidenceValidatorTests
{
    private const string PurchaseText = """
        Hola Laura,
        ¡Gracias por tu compra! Recibimos tu pedido.
        Pedido: TM-2026-08812
        Fecha: 14/08/2026
        Producto: Televisor 55" UltraVision x1
        Subtotal: $1.250.000
        Envío: $0
        Total pagado: $1.250.000 COP
        Medio de pago: tarjeta terminada en ****4821
        Gracias por comprar en TiendaMax.
        """;

    private const string StatementText = """
        Banco Andino
        Tu extracto de septiembre de 2026 está disponible.
        Periodo: 01/09/2026 - 30/09/2026
        Pago total: $2.345.600
        """;

    private static readonly EvidenceValidator Validator = new(FixedTimeProvider.Default);

    private static CleanEmail Email(string text, string subject = "Confirmación de tu pedido TM-2026-08812") =>
        new("msg-t", new EmailAddress("TiendaMax", "pedidos@tiendamax.example"), subject, text, false, 1, []);

    private static PurchaseData ValidPurchase() => new(
        Merchant: new("TiendaMax", "TiendaMax"),
        Amount: new(1_250_000m, "Total pagado: $1.250.000 COP"),
        Currency: new("COP", "$1.250.000 COP"),
        Date: new(new DateOnly(2026, 8, 14), "Fecha: 14/08/2026"),
        OrderId: new("TM-2026-08812", "Pedido: TM-2026-08812"));

    private static StatementData ValidStatement() => new(
        Institution: new("Banco Andino", "Banco Andino"),
        Type: new("statement", "Tu extracto de septiembre de 2026"),
        Period: new("2026-09", "Periodo: 01/09/2026 - 30/09/2026"),
        Amount: new(2_345_600m, "Pago total: $2.345.600"));

    [Fact]
    public void Valid_purchase_with_literal_evidence_is_accepted()
    {
        var result = Validator.Validate(ValidPurchase(), Email(PurchaseText));

        result.IsValid.Should().BeTrue();
        result.Issues.Should().BeEmpty();
    }

    [Fact]
    public void Evidence_matches_after_normalization_of_case_accents_and_spaces()
    {
        var purchase = ValidPurchase() with
        {
            Amount = new(1_250_000m, "TOTAL   PAGADO:\n$1.250.000 cop"),
            Merchant = new("TiendaMax", "tiendamax"),
        };

        Validator.Validate(purchase, Email(PurchaseText)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Evidence_can_come_from_the_subject()
    {
        var purchase = ValidPurchase() with { OrderId = new("TM-2026-08812", "pedido TM-2026-08812") };

        Validator.Validate(purchase, Email(PurchaseText)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Evidence_can_come_from_the_sender()
    {
        var text = PurchaseText.Replace("Gracias por comprar en TiendaMax.", string.Empty);
        var purchase = ValidPurchase() with { Merchant = new("TiendaMax", "TiendaMax") };

        Validator.Validate(purchase, Email(text)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Evidence_copied_with_the_From_label_is_found()
    {
        // Real run (msg-012 etc.): the model copied the whole sender line it was shown, label included.
        var text = PurchaseText.Replace("Gracias por comprar en TiendaMax.", string.Empty);
        var purchase = ValidPurchase() with { Merchant = new("TiendaMax", "From: TiendaMax <pedidos@tiendamax.example>") };

        Validator.Validate(purchase, Email(text)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Evidence_copied_with_the_Subject_label_is_found()
    {
        var purchase = ValidPurchase() with
        {
            OrderId = new("TM-2026-08812", "Subject: Confirmación de tu pedido TM-2026-08812"),
        };

        Validator.Validate(purchase, Email(PurchaseText)).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("From: TiendaMax <pedidos@tiendamax.example> Subject: Confirmación")]
    [InlineData("Subject: Confirmación de tu pedido TM-2026-08812 Hola Laura")]
    [InlineData("From: TiendaMax")]
    public void Labeled_evidence_must_still_match_one_line_exactly(string evidence)
    {
        // "From: TiendaMax" is part of the sender line the model saw, so it is found.
        // The other two stitch the sender or subject line to the next line, so they are not.
        var purchase = ValidPurchase() with { Merchant = new("TiendaMax", evidence) };

        var found = !Validator.Validate(purchase, Email(PurchaseText)).Issues
            .Contains(new ValidationIssue(ValidationCodes.EvidenceNotFound, "Merchant", IssueSeverity.Error));

        found.Should().Be(evidence == "From: TiendaMax");
    }

    [Fact]
    public void A_label_never_makes_fabricated_evidence_valid()
    {
        var purchase = ValidPurchase() with { Merchant = new("OtraTienda", "From: OtraTienda <ventas@otra.example>") };

        Validator.Validate(purchase, Email(PurchaseText)).Issues
            .Should().Contain(new ValidationIssue(ValidationCodes.EvidenceNotFound, "Merchant", IssueSeverity.Error));
    }

    [Fact]
    public void Evidence_spanning_sender_and_body_is_not_found()
    {
        var purchase = ValidPurchase() with { Merchant = new("TiendaMax", "pedidos@tiendamax.example Hola Laura") };

        Validator.Validate(purchase, Email(PurchaseText)).Issues
            .Should().Contain(new ValidationIssue(ValidationCodes.EvidenceNotFound, "Merchant", IssueSeverity.Error));
    }

    [Fact]
    public void Fabricated_evidence_is_EvidenceNotFound()
    {
        var purchase = ValidPurchase() with { OrderId = new("TM-9999", "Pedido: TM-9999") };

        var result = Validator.Validate(purchase, Email(PurchaseText));

        result.IsValid.Should().BeFalse();
        result.Issues.Should().ContainSingle()
            .Which.Should().Be(new ValidationIssue(ValidationCodes.EvidenceNotFound, "OrderId", IssueSeverity.Error));
    }

    [Fact]
    public void Empty_evidence_is_EvidenceNotFound()
    {
        var purchase = ValidPurchase() with { Merchant = new("TiendaMax", "  ") };

        Validator.Validate(purchase, Email(PurchaseText)).Issues
            .Should().Contain(new ValidationIssue(ValidationCodes.EvidenceNotFound, "Merchant", IssueSeverity.Error));
    }

    [Fact]
    public void Amount_that_differs_from_its_evidence_is_ValueMismatch()
    {
        var text = PurchaseText.Replace("Total pagado: $1.250.000 COP", "Total pagado: $125.000");
        var purchase = ValidPurchase() with
        {
            Amount = new(1_250_000m, "Total pagado: $125.000"),
            Currency = new("COP", "Total pagado: $125.000"),
        };

        var result = Validator.Validate(purchase, Email(text));

        result.IsValid.Should().BeFalse();
        result.Issues.Should().Contain(new ValidationIssue(ValidationCodes.ValueMismatch, "Amount", IssueSeverity.Error));
    }

    [Fact]
    public void Amount_evidence_without_a_parsable_amount_is_ValueMismatch()
    {
        var purchase = ValidPurchase() with { Amount = new(1_250_000m, "Gracias por tu compra") };

        Validator.Validate(purchase, Email(PurchaseText)).Issues
            .Should().Contain(new ValidationIssue(ValidationCodes.ValueMismatch, "Amount", IssueSeverity.Error));
    }

    [Fact]
    public void Amount_is_read_from_the_amount_after_the_total_keyword()
    {
        // Evidence spans the subtotal and the total; the value must be the total.
        var text = "Subtotal: $80.000 Envío: $9.900 Total: $89.900";
        var purchase = ValidPurchase() with
        {
            Amount = new(80_000m, text),
            Currency = new("COP", "$89.900"),
            OrderId = null,
        };

        Validator.Validate(purchase, Email(text + "\nFecha: 14/08/2026\nTiendaMax")).Issues
            .Should().Contain(new ValidationIssue(ValidationCodes.ValueMismatch, "Amount", IssueSeverity.Error));
    }

    [Fact]
    public void Currency_that_differs_from_the_amount_evidence_is_ValueMismatch()
    {
        var purchase = ValidPurchase() with { Currency = new("USD", "COP") };

        Validator.Validate(purchase, Email(PurchaseText)).Issues
            .Should().Contain(new ValidationIssue(ValidationCodes.ValueMismatch, "Currency", IssueSeverity.Error));
    }

    [Fact]
    public void Date_that_differs_from_its_evidence_is_ValueMismatch()
    {
        var purchase = ValidPurchase() with { Date = new(new DateOnly(2026, 8, 15), "Fecha: 14/08/2026") };

        Validator.Validate(purchase, Email(PurchaseText)).Issues
            .Should().ContainSingle()
            .Which.Should().Be(new ValidationIssue(ValidationCodes.ValueMismatch, "Date", IssueSeverity.Error));
    }

    [Fact]
    public void Order_id_must_appear_literally_in_its_evidence()
    {
        var purchase = ValidPurchase() with { OrderId = new("TM-2026-08813", "Pedido: TM-2026-08812") };

        Validator.Validate(purchase, Email(PurchaseText)).Issues
            .Should().ContainSingle()
            .Which.Should().Be(new ValidationIssue(ValidationCodes.ValueMismatch, "OrderId", IssueSeverity.Error));
    }

    [Fact]
    public void Merchant_must_appear_literally_in_its_evidence()
    {
        var purchase = ValidPurchase() with { Merchant = new("Tienda Max S.A.", "TiendaMax") };

        Validator.Validate(purchase, Email(PurchaseText)).Issues
            .Should().ContainSingle()
            .Which.Should().Be(new ValidationIssue(ValidationCodes.ValueMismatch, "Merchant", IssueSeverity.Error));
    }

    [Theory]
    [InlineData("Merchant")]
    [InlineData("Amount")]
    [InlineData("Currency")]
    [InlineData("Date")]
    public void Missing_required_purchase_field_is_MissingField(string field)
    {
        var purchase = field switch
        {
            "Merchant" => ValidPurchase() with { Merchant = null },
            "Amount" => ValidPurchase() with { Amount = null },
            "Currency" => ValidPurchase() with { Currency = null },
            _ => ValidPurchase() with { Date = null },
        };

        var result = Validator.Validate(purchase, Email(PurchaseText));

        result.IsValid.Should().BeFalse();
        result.Issues.Should().Contain(new ValidationIssue(ValidationCodes.MissingField, field, IssueSeverity.Error));
    }

    [Fact]
    public void Missing_order_id_is_allowed()
    {
        var purchase = ValidPurchase() with { OrderId = null };

        Validator.Validate(purchase, Email(PurchaseText)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Zero_amount_is_InvalidValue()
    {
        var purchase = ValidPurchase() with { Amount = new(0m, "Envío: $0"), Currency = new("COP", "$1.250.000 COP") };

        Validator.Validate(purchase, Email(PurchaseText)).Issues
            .Should().Contain(new ValidationIssue(ValidationCodes.InvalidValue, "Amount", IssueSeverity.Error));
    }

    [Fact]
    public void Currency_other_than_COP_or_USD_is_InvalidValue()
    {
        var text = PurchaseText + "\nTotal pagado: EUR 45.00";
        var purchase = ValidPurchase() with { Currency = new("EUR", "EUR 45.00") };

        Validator.Validate(purchase, Email(text)).Issues
            .Should().Contain(new ValidationIssue(ValidationCodes.InvalidValue, "Currency", IssueSeverity.Error));
    }

    [Theory]
    [InlineData("Fecha: 14/12/2026", 2026, 12, 14)]
    [InlineData("Fecha: 14/08/2024", 2024, 8, 14)]
    public void Date_in_the_future_or_older_than_two_years_is_InvalidValue(string evidence, int y, int m, int d)
    {
        var text = PurchaseText.Replace("Fecha: 14/08/2026", evidence);
        var purchase = ValidPurchase() with { Date = new(new DateOnly(y, m, d), evidence) };

        Validator.Validate(purchase, Email(text)).Issues
            .Should().ContainSingle()
            .Which.Should().Be(new ValidationIssue(ValidationCodes.InvalidValue, "Date", IssueSeverity.Error));
    }

    [Fact]
    public void Date_exactly_two_years_old_is_accepted()
    {
        var text = PurchaseText.Replace("Fecha: 14/08/2026", "Fecha: 13/11/2024");
        var purchase = ValidPurchase() with { Date = new(new DateOnly(2024, 11, 13), "Fecha: 13/11/2024") };

        Validator.Validate(purchase, Email(text)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Amount_evidence_without_total_keyword_is_only_a_warning()
    {
        var purchase = ValidPurchase() with { Amount = new(1_250_000m, "Subtotal: $1.250.000") };

        var result = Validator.Validate(purchase, Email(PurchaseText));

        result.IsValid.Should().BeTrue();
        result.Issues.Should().ContainSingle()
            .Which.Should().Be(new ValidationIssue(ValidationCodes.TotalNotConfirmed, "Amount", IssueSeverity.Warning));
    }

    [Theory]
    [InlineData("Total charged: $1,250.00 USD")]
    [InlineData("Paid: $1,250.00 USD")]
    [InlineData("Valor cobrado: $1,250.00 USD")]
    public void English_and_spanish_total_keywords_confirm_the_total(string evidence)
    {
        var text = "ElectroCumbre\nOrder date: September 7, 2026\n" + evidence;
        var purchase = new PurchaseData(
            new("ElectroCumbre", "ElectroCumbre"),
            new(1250.00m, evidence),
            new("USD", evidence),
            new(new DateOnly(2026, 9, 7), "September 7, 2026"),
            null);

        Validator.Validate(purchase, Email(text, "Order")).Issues.Should().BeEmpty();
    }

    [Fact]
    public void Valid_statement_is_accepted()
    {
        var result = Validator.Validate(ValidStatement(), Email(StatementText, "Tu extracto"));

        result.IsValid.Should().BeTrue();
        result.Issues.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Institution")]
    [InlineData("Type")]
    [InlineData("Period")]
    public void Missing_required_statement_field_is_MissingField(string field)
    {
        var statement = field switch
        {
            "Institution" => ValidStatement() with { Institution = null },
            "Type" => ValidStatement() with { Type = null },
            _ => ValidStatement() with { Period = null },
        };

        Validator.Validate(statement, Email(StatementText)).Issues
            .Should().Contain(new ValidationIssue(ValidationCodes.MissingField, field, IssueSeverity.Error));
    }

    [Fact]
    public void Statement_amount_is_optional()
    {
        Validator.Validate(ValidStatement() with { Amount = null }, Email(StatementText)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Statement_amount_mismatch_is_ValueMismatch()
    {
        var statement = ValidStatement() with { Amount = new(2_345m, "Pago total: $2.345.600") };

        Validator.Validate(statement, Email(StatementText)).Issues
            .Should().ContainSingle()
            .Which.Should().Be(new ValidationIssue(ValidationCodes.ValueMismatch, "Amount", IssueSeverity.Error));
    }

    [Theory]
    [InlineData("2026-9")]
    [InlineData("septiembre 2026")]
    [InlineData("2026-13")]
    [InlineData("2026-Q5")]
    public void Malformed_period_is_InvalidValue(string period)
    {
        var statement = ValidStatement() with { Period = new(period, "Periodo: 01/09/2026 - 30/09/2026") };

        Validator.Validate(statement, Email(StatementText)).Issues
            .Should().ContainSingle()
            .Which.Should().Be(new ValidationIssue(ValidationCodes.InvalidValue, "Period", IssueSeverity.Error));
    }

    [Theory]
    [InlineData("2026-09")]
    [InlineData("2026-Q3")]
    public void Month_and_quarter_periods_are_valid(string period)
    {
        var statement = ValidStatement() with { Period = new(period, "Periodo: 01/09/2026 - 30/09/2026") };

        Validator.Validate(statement, Email(StatementText)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Statement_type_must_be_statement_or_alert()
    {
        var statement = ValidStatement() with { Type = new("promotion", "Tu extracto de septiembre de 2026") };

        Validator.Validate(statement, Email(StatementText)).Issues
            .Should().ContainSingle()
            .Which.Should().Be(new ValidationIssue(ValidationCodes.InvalidValue, "Type", IssueSeverity.Error));
    }

    [Fact]
    public void Institution_must_appear_literally_in_its_evidence()
    {
        var statement = ValidStatement() with { Institution = new("Banco Andino S.A.", "Banco Andino") };

        Validator.Validate(statement, Email(StatementText)).Issues
            .Should().ContainSingle()
            .Which.Should().Be(new ValidationIssue(ValidationCodes.ValueMismatch, "Institution", IssueSeverity.Error));
    }

    [Fact]
    public void Unknown_extraction_type_throws()
    {
        var act = () => Validator.Validate("not an extraction", Email(PurchaseText));

        act.Should().Throw<ArgumentException>();
    }
}
