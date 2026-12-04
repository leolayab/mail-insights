using System.Diagnostics;
using FluentAssertions;
using MailInsights.Core;
using MailInsights.Core.Categories;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Rules;

namespace MailInsights.Tests.Unit.Core.Rules;

/// <summary>The deterministic rule engine on a small fictional configuration (ids as in the comments).</summary>
public class RuleEngineTests
{
    private const int Adv = DemoCategories.AdvertisingId;
    private const int Edu = DemoCategories.EducationId;
    private const int Pur = DemoCategories.PurchasesId;
    private const int Fin = DemoCategories.FinancialId;

    private static readonly TrustedSenderDefinition Bank = new(1, "banco.example", "Banco Uno", SenderKind.Bank);
    private static readonly TrustedSenderDefinition Store = new(2, "tienda.example", "Tienda Mega", SenderKind.Store);
    private static readonly TrustedSenderDefinition School = new(3, "escuela.example", "Escuela Alfa", SenderKind.Education);

    private static readonly IReadOnlyList<RuleDefinition> BaseRules =
    [
        new(1, Fin, RuleType.SenderDomain, "banco.example", 0.5),
        new(2, Pur, RuleType.SenderDomain, "tienda.example", 0.5),
        new(3, Adv, RuleType.SenderDomain, "tienda.example", 0.5),
        new(4, Edu, RuleType.SenderDomain, "escuela.example", 1.0),
        new(10, Adv, RuleType.SubjectContains, "descuento", 2.0),
        new(11, Adv, RuleType.BodyContains, "cancela tu suscripción", 2.0),
        new(12, Adv, RuleType.BodyContains, "cupos limitados", 1.5),
        new(20, Pur, RuleType.SubjectContains, "confirmación de tu pedido", 2.0),
        new(21, Pur, RuleType.BodyContains, "total pagado", 2.0),
        new(22, Pur, RuleType.BodyContains, "gracias por tu compra", 2.0),
        new(30, Fin, RuleType.SubjectContains, "extracto", 2.5),
        new(31, Fin, RuleType.BodyContains, "pago mínimo", 1.5),
        new(40, Edu, RuleType.SubjectContains, "inscripción", 2.5),
    ];

    private static RuleEngine Engine(IEnumerable<RuleDefinition>? extra = null, RuleSettings? settings = null, CategorySet? categories = null, Action<int>? onTimeout = null) =>
        new(new RuleConfig(BaseRules.Concat(extra ?? []).ToList(), [Bank, Store, School], settings ?? RuleSettings.Default), categories ?? DemoCategories.Set, onTimeout);

    private static readonly RuleEngine Default = Engine();

    private static CleanEmail Email(string fromName, string fromAddress, string subject, string text) =>
        new("t", new EmailAddress(fromName, fromAddress), subject, text, false, 0, []);

    private static RuleResult Classify(string name, string address, string subject, string text) =>
        Default.Classify(Email(name, address, subject, text));

    [Fact]
    public void Trusted_domain_alone_is_never_enough()
    {
        var result = Classify("Banco Uno", "alertas@banco.example", "Hola", "Un mensaje.");

        result.CategoryId.Should().BeNull();
        result.Confidence.Should().BeLessThan(RuleSettings.Default.MinConfidence);
        result.MatchedRules.Should().Contain("trusted:1:bank").And.Contain("rule:1:SenderDomain:5:+0.5");
        result.Suspicious.Should().BeFalse();
    }

    [Fact]
    public void Subdomain_matches_and_look_alike_does_not()
    {
        Classify("Banco Uno", "x@mail.banco.example", "Tu extracto", "Pago mínimo: $10.000").CategoryId.Should().Be(Fin);

        var lookAlike = Classify("Alertas", "x@banco.example.evil", "Tu extracto", "Pago mínimo: $10.000");
        lookAlike.MatchedRules.Should().NotContain(r => r.StartsWith("trusted:", StringComparison.Ordinal) || r.StartsWith("rule:1:", StringComparison.Ordinal));
        lookAlike.CategoryId.Should().BeNull();
    }

    [Fact]
    public void Matched_rules_hold_ids_types_and_categories_never_values()
    {
        var result = Classify("X", "x@otro.example", "Gran descuento", "Si quieres, cancela tu suscripción aquí.");

        result.MatchedRules.Should().Equal("rule:10:SubjectContains:2:+2", "rule:11:BodyContains:2:+2");
        string.Join(" ", result.MatchedRules).Should().NotContain("descuento").And.NotContain("suscrip");
    }

    [Fact]
    public void Subject_rules_do_not_fire_on_the_body_and_keywords_match_whole_words()
    {
        Classify("X", "x@otro.example", "Hola", "Gran descuento").MatchedRules.Should().BeEmpty();
        Classify("X", "x@otro.example", "Descuentos", "subtotal pagados").MatchedRules.Should().BeEmpty();
    }

    [Fact]
    public void Matching_ignores_case_and_accents_in_both_directions()
    {
        var result = Classify("X", "x@otro.example", "CONFIRMACION DE TU PEDIDO", "Total Pagado: $1");
        result.MatchedRules.Should().Contain("rule:20:SubjectContains:4:+2").And.Contain("rule:21:BodyContains:4:+2");

        var engine = Engine([new(50, Edu, RuleType.SubjectContains, "Calificacion", 2.5)]);
        engine.Classify(Email("X", "x@otro.example", "Tu CALIFICACIÓN final", "")).MatchedRules.Should().Contain("rule:50:SubjectContains:3:+2.5");
    }

    [Fact]
    public void A_rule_counts_once_even_if_repeated()
    {
        var result = Classify("X", "x@otro.example", "Hola", "total pagado, total pagado, total pagado");

        result.MatchedRules.Should().ContainSingle();
        result.CategoryId.Should().BeNull("2 points of evidence are below the minimum");
    }

    [Fact]
    public void Domain_plus_keywords_decide_with_high_confidence()
    {
        var result = Classify("Tienda Mega", "pedidos@tienda.example", "Confirmación de tu pedido T-1", "¡Gracias por tu compra! Total pagado: $1.250.000");

        result.CategoryId.Should().Be(Pur);
        result.Confidence.Should().BeGreaterThanOrEqualTo(RuleSettings.Default.MinConfidence);
        result.MatchedRules.Should().Contain(["trusted:2:store", "rule:2:SenderDomain:4:+0.5", "rule:20:SubjectContains:4:+2", "rule:22:BodyContains:4:+2", "rule:21:BodyContains:4:+2"]);
    }

    [Fact]
    public void Mixed_or_weak_evidence_is_left_to_the_model()
    {
        Classify("Tienda Mega", "ofertas@tienda.example", "Gran descuento", "Gracias por tu compra. Total pagado: $1. Cancela tu suscripción aquí.")
            .CategoryId.Should().BeNull();

        var weak = Classify("X", "x@otro.example", "Gran descuento", "Hola");
        weak.CategoryId.Should().BeNull();
        weak.Confidence.Should().BeApproximately(2.0 / 3.0, 1e-9, "MinEvidence 3 caps confidence for 2 points");
    }

    [Fact]
    public void No_evidence_gives_zero_confidence()
    {
        Classify("Ana", "ana@correo.example", "Asado el sábado", "¿Vienes?").Should().BeEquivalentTo(new RuleResult(null, 0, [], false));
    }

    [Fact]
    public void Exclusion_rule_subtracts_from_its_category()
    {
        var email = Email("Tienda Mega", "news@tienda.example", "Confirmación de tu pedido", "Gracias por tu compra. Newsletter semanal.");
        Default.Classify(email).CategoryId.Should().Be(Pur, "precondition");

        var result = Engine([new(60, Pur, RuleType.BodyContains, "newsletter", 3.0, IsExclusion: true)]).Classify(email);

        result.CategoryId.Should().BeNull();
        result.MatchedRules.Should().Contain("rule:60:BodyContains:4:-3");
    }

    [Fact]
    public void Exclusions_never_make_a_score_negative()
    {
        var engine = Engine([new(60, Pur, RuleType.BodyContains, "newsletter", 10.0, IsExclusion: true)]);

        var result = engine.Classify(Email("X", "x@otro.example", "Gran descuento", "Cancela tu suscripción. Cupos limitados. Newsletter."));

        result.CategoryId.Should().Be(Adv);
        result.Confidence.Should().Be(1.0, "Purchases floors at 0 and adds nothing to the total");
    }

    [Fact]
    public void Threshold_and_margin_come_from_the_settings()
    {
        // Advertising 4, Purchases 0.5 (store domain) + Advertising 0.5: confidence 4.5/5 = 0.9, margin 0.8.
        var email = Email("Tienda Mega", "ofertas@tienda.example", "Gran descuento", "Cancela tu suscripción.");

        Engine().Classify(email).CategoryId.Should().Be(Adv);
        Engine(settings: RuleSettings.Default with { MinConfidence = 0.95 }).Classify(email).CategoryId.Should().BeNull();
        Engine(settings: RuleSettings.Default with { MinMargin = 0.85 }).Classify(email).CategoryId.Should().BeNull();
        Engine(settings: RuleSettings.Default with { MinEvidence = 10 }).Classify(email).CategoryId.Should().BeNull();
    }

    [Fact]
    public void Statement_categories_need_a_trusted_bank_sender()
    {
        var untrusted = Classify("Reportes", "x@otro.example", "Tu extracto mensual", "Pago mínimo: $10.000");
        untrusted.CategoryId.Should().BeNull();
        untrusted.MatchedRules.Should().Contain(RuleEngine.StatementGateRule);

        Classify("X", "x@otro.example", "Gran descuento en tu extracto", "Cancela tu suscripción.").CategoryId
            .Should().BeNull("statement evidence from an untrusted sender makes the email unclear");
        Classify("Banco Uno", "notificaciones@banco.example", "Tu extracto de septiembre", "Pago mínimo: $185.000").CategoryId.Should().Be(Fin);
        Classify("Banco Uno", "promos@banco.example", "Gran descuento", "Cupos limitados. Cancela tu suscripción aquí.").CategoryId.Should().Be(Adv);
    }

    [Fact]
    public void Statement_gate_follows_the_extraction_type_not_the_name()
    {
        var renamed = new CategorySet(DemoCategories.Set.Active.Select(c => c.Id == Fin ? c with { Name = "Banca" } : c));

        var result = Engine(categories: renamed).Classify(Email("Reportes", "x@otro.example", "Tu extracto", "Pago mínimo: $1"));

        result.CategoryId.Should().BeNull();
        result.MatchedRules.Should().Contain(RuleEngine.StatementGateRule);
    }

    [Fact]
    public void Display_name_of_a_trusted_organization_from_an_untrusted_domain_is_suspicious()
    {
        var result = Classify("Banco Uno - Seguridad", "seguridad@banc0uno-verifica.example", "Tu extracto", "Pago mínimo: $10.000. Gran descuento, cancela tu suscripción.");

        result.Suspicious.Should().BeTrue();
        result.CategoryId.Should().BeNull();
        result.MatchedRules.Should().Contain("suspicious:1");
        string.Join(" ", result.MatchedRules).Should().NotContain("banc0uno", "the sender controls that domain");

        var strong = Classify("TIENDA MEGA", "ventas@tienda-mega.example", "Confirmación de tu pedido", "Gracias por tu compra. Total pagado: $1");
        strong.Suspicious.Should().BeTrue();
        strong.CategoryId.Should().BeNull("suspicious senders always go to the model");
    }

    [Theory]
    [InlineData("Banco Uno", "alertas@banco.example")]
    [InlineData("Banco Unoxx", "x@otro.example")]
    [InlineData("Ana", "ana@correo.example")]
    public void Not_suspicious_when_domain_is_trusted_or_name_does_not_match(string name, string address)
    {
        Classify(name, address, "Hola", "Hola").Suspicious.Should().BeFalse();
    }

    [Fact]
    public void Sender_address_rules_match_the_exact_address_ignoring_case()
    {
        var engine = Engine([new(70, Edu, RuleType.SenderAddress, "profe@correo.example", 3.0)]);

        engine.Classify(Email("Profe", "Profe@Correo.Example", "Hola", "")).CategoryId.Should().Be(Edu);
        engine.Classify(Email("Profe", "otro@correo.example", "Hola", "")).CategoryId.Should().BeNull();
    }

    [Fact]
    public void Subject_regex_rules_match_case_and_accent_insensitively()
    {
        var engine = Engine([new(80, Pur, RuleType.SubjectRegex, @"^pedido\s+n[°º]?\s*\d{4,}$", 3.0), new(81, Edu, RuleType.SubjectRegex, "calificación (final|parcial)", 3.0)]);

        engine.Classify(Email("X", "x@otro.example", "PEDIDO Nº 12345", "")).CategoryId.Should().Be(Pur);
        engine.Classify(Email("X", "x@otro.example", "Calificacion FINAL disponible", "")).CategoryId.Should().Be(Edu);
        engine.Classify(Email("X", "x@otro.example", "Tu pedido 12", "")).MatchedRules.Should().BeEmpty();
    }

    [Fact]
    public void A_catastrophic_regex_times_out_quickly_counts_as_no_match_and_reports_only_the_rule_id()
    {
        var timedOut = new List<int>();
        var engine = Engine([new(90, Adv, RuleType.SubjectRegex, "^(a+)+$", 3.0)], onTimeout: timedOut.Add);
        var subject = new string('a', 5_000) + "!";

        var watch = Stopwatch.StartNew();
        var result = engine.Classify(Email("X", "x@otro.example", subject, ""));
        watch.Stop();

        result.MatchedRules.Should().BeEmpty();
        timedOut.Should().Equal(90);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Rules_of_inactive_categories_are_ignored()
    {
        var withoutAds = new CategorySet(DemoCategories.Set.Active.Where(c => c.Id != Adv));

        var result = Engine(categories: withoutAds).Classify(Email("X", "x@otro.example", "Gran descuento", "Cancela tu suscripción. Cupos limitados."));

        result.CategoryId.Should().BeNull();
        result.MatchedRules.Should().BeEmpty();
    }

    [Fact]
    public void Trusted_sender_of_an_address_is_found_for_the_classifier_context()
    {
        Default.TrustedSenderOf(new EmailAddress("x", "a@mail.tienda.example")).Should().Be(new TrustedSender("Tienda Mega", SenderKind.Store));
        Default.TrustedSenderOf(new EmailAddress("x", "a@tienda.example.evil")).Should().BeNull();
    }
}
