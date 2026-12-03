using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Core;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Rules;

namespace MailInsights.Tests.Unit.Core.Rules;

public class RuleClassifierTests
{
    private static readonly RulesConfig Config = RulesConfigLoader.Parse("""
        {
          "minEvidence": 3.0,
          "trustedSenders": {
            "banco.example": { "organization": "Banco Uno", "kind": "bank" },
            "tienda.example": { "organization": "Tienda Mega", "kind": "store" },
            "escuela.example": { "organization": "Escuela Alfa", "kind": "education" }
          },
          "kindWeights": {
            "bank": { "Financial": 0.5 },
            "store": { "Purchases": 0.5, "Advertising": 0.5 },
            "education": { "Education": 1.0 }
          },
          "keywords": {
            "Advertising": {
              "subject": [ { "term": "descuento", "weight": 2.0 } ],
              "body": [ { "term": "cancela tu suscripción", "weight": 2.0 }, { "term": "cupos limitados", "weight": 1.5 } ]
            },
            "Purchases": {
              "subject": [ { "term": "confirmación de tu pedido", "weight": 2.0 } ],
              "body": [ { "term": "total pagado", "weight": 2.0 }, { "term": "gracias por tu compra", "weight": 2.0 } ]
            },
            "Financial": {
              "subject": [ { "term": "extracto", "weight": 2.5 } ],
              "body": [ { "term": "pago mínimo", "weight": 1.5 } ]
            },
            "Education": {
              "subject": [ { "term": "inscripción", "weight": 2.5 } ],
              "body": []
            }
          }
        }
        """);

    private static readonly RuleClassifier Classifier = new(Config, DemoCategories.Set);

    private static CleanEmail Email(string fromName, string fromAddress, string subject, string text) =>
        new("t", new EmailAddress(fromName, fromAddress), subject, text, false, 0, []);

    [Fact]
    public void Trusted_domain_alone_is_never_enough()
    {
        var result = Classifier.Classify(Email("Banco Uno", "alertas@banco.example", "Hola", "Un mensaje."));

        result.CategoryId.Should().BeNull();
        result.Confidence.Should().BeLessThan(RuleClassifier.MinConfidence);
        result.MatchedRules.Should().Contain(r => r.StartsWith("sender:banco.example"));
        result.Suspicious.Should().BeFalse();
    }

    [Fact]
    public void Subdomain_of_a_trusted_domain_is_trusted()
    {
        var result = Classifier.Classify(Email("Banco Uno", "x@mail.banco.example", "Tu extracto", "Pago mínimo: $10.000"));

        result.CategoryId.Should().Be(DemoCategories.FinancialId);
        result.MatchedRules.Should().Contain(r => r.StartsWith("sender:banco.example"));
    }

    [Fact]
    public void Look_alike_domain_is_not_trusted()
    {
        var result = Classifier.Classify(Email("Alertas", "x@banco.example.evil", "Tu extracto", "Pago mínimo: $10.000"));

        result.MatchedRules.Should().NotContain(r => r.StartsWith("sender:"));
        result.CategoryId.Should().BeNull();
    }

    [Fact]
    public void Subject_keyword_fires()
    {
        var result = Classifier.Classify(Email("X", "x@otro.example", "Gran descuento", "Hola"));

        result.MatchedRules.Should().Contain("subject:2:'descuento'+2");
    }

    [Fact]
    public void Body_keyword_fires()
    {
        var result = Classifier.Classify(Email("X", "x@otro.example", "Hola", "Si quieres, cancela tu suscripción aquí."));

        result.MatchedRules.Should().Contain("body:2:'cancela tu suscripción'+2");
    }

    [Fact]
    public void Subject_keywords_do_not_fire_on_the_body()
    {
        var result = Classifier.Classify(Email("X", "x@otro.example", "Hola", "Gran descuento"));

        result.MatchedRules.Should().BeEmpty();
    }

    [Fact]
    public void Keywords_ignore_case_and_accents()
    {
        var result = Classifier.Classify(Email("X", "x@otro.example", "CONFIRMACION DE TU PEDIDO", "Total Pagado: $1"));

        result.MatchedRules.Should().Contain("subject:4:'confirmación de tu pedido'+2")
            .And.Contain("body:4:'total pagado'+2");
    }

    [Fact]
    public void Keywords_match_whole_words_only()
    {
        var result = Classifier.Classify(Email("X", "x@otro.example", "Descuentos", "subtotal pagados"));

        result.MatchedRules.Should().BeEmpty();
    }

    [Fact]
    public void A_keyword_counts_once_even_if_repeated()
    {
        var result = Classifier.Classify(Email("X", "x@otro.example", "Hola", "total pagado, total pagado, total pagado"));

        result.MatchedRules.Should().ContainSingle(r => r.Contains("total pagado"));
        result.CategoryId.Should().BeNull("2 points of evidence are below the minimum");
    }

    [Fact]
    public void Strong_dominant_evidence_classifies_with_high_confidence()
    {
        var result = Classifier.Classify(Email("Tienda Mega", "pedidos@tienda.example",
            "Confirmación de tu pedido T-1", "¡Gracias por tu compra! Total pagado: $1.250.000"));

        result.CategoryId.Should().Be(DemoCategories.PurchasesId);
        result.Confidence.Should().BeGreaterThanOrEqualTo(RuleClassifier.MinConfidence);
        result.MatchedRules.Should().Contain("kind:store->4+0.5")
            .And.Contain("subject:4:'confirmación de tu pedido'+2")
            .And.Contain("body:4:'gracias por tu compra'+2")
            .And.Contain("body:4:'total pagado'+2");
    }

    [Fact]
    public void Mixed_evidence_is_left_to_the_model()
    {
        var result = Classifier.Classify(Email("Tienda Mega", "ofertas@tienda.example",
            "Gran descuento", "Gracias por tu compra. Total pagado: $1. Cancela tu suscripción aquí."));

        result.CategoryId.Should().BeNull();
        result.Confidence.Should().BeLessThan(RuleClassifier.MinConfidence);
    }

    [Fact]
    public void Weak_evidence_is_left_to_the_model()
    {
        var result = Classifier.Classify(Email("X", "x@otro.example", "Gran descuento", "Hola"));

        result.CategoryId.Should().BeNull();
        result.Confidence.Should().BeApproximately(2.0 / 3.0, 1e-9, "minEvidence 3 caps confidence for 2 points");
    }

    [Fact]
    public void No_evidence_gives_zero_confidence()
    {
        var result = Classifier.Classify(Email("Ana", "ana@correo.example", "Asado el sábado", "¿Vienes?"));

        result.Should().BeEquivalentTo(new RuleResult(null, 0, [], false));
    }

    [Fact]
    public void Financial_needs_a_trusted_bank_sender()
    {
        var result = Classifier.Classify(Email("Reportes", "x@otro.example", "Tu extracto mensual", "Pago mínimo: $10.000"));

        result.CategoryId.Should().BeNull();
        result.MatchedRules.Should().Contain(RuleClassifier.StatementGateRule);
    }

    [Fact]
    public void Financial_gate_evidence_still_lowers_other_categories()
    {
        var result = Classifier.Classify(Email("X", "x@otro.example", "Gran descuento en tu extracto", "Cancela tu suscripción."));

        result.CategoryId.Should().BeNull("Financial evidence from an untrusted sender makes the email unclear");
    }

    [Fact]
    public void Trusted_bank_with_statement_keywords_is_financial()
    {
        var result = Classifier.Classify(Email("Banco Uno", "notificaciones@banco.example", "Tu extracto de septiembre", "Pago mínimo: $185.000"));

        result.CategoryId.Should().Be(DemoCategories.FinancialId);
        result.MatchedRules.Should().Contain("kind:bank->5+0.5");
    }

    [Fact]
    public void Trusted_bank_promotion_is_advertising_not_financial()
    {
        var result = Classifier.Classify(Email("Banco Uno", "promos@banco.example", "Gran descuento", "Cupos limitados. Cancela tu suscripción aquí."));

        result.CategoryId.Should().Be(DemoCategories.AdvertisingId);
    }

    [Fact]
    public void Display_name_of_a_trusted_organization_from_an_untrusted_domain_is_suspicious()
    {
        var result = Classifier.Classify(Email("Banco Uno - Seguridad", "seguridad@banc0uno-verifica.example",
            "Tu extracto", "Pago mínimo: $10.000. Gran descuento, cancela tu suscripción."));

        result.Suspicious.Should().BeTrue();
        result.CategoryId.Should().BeNull();
        result.MatchedRules.Should().Contain(r => r.StartsWith("suspicious:") && r.Contains("Banco Uno"));
    }

    [Fact]
    public void Suspicious_email_with_strong_non_financial_evidence_still_goes_to_the_model()
    {
        var result = Classifier.Classify(Email("TIENDA MEGA", "ventas@tienda-mega.example",
            "Confirmación de tu pedido", "Gracias por tu compra. Total pagado: $1"));

        result.Suspicious.Should().BeTrue();
        result.CategoryId.Should().BeNull();
    }

    [Theory]
    [InlineData("Banco Uno", "alertas@banco.example")]
    [InlineData("Banco Unoxx", "x@otro.example")]
    [InlineData("Ana", "ana@correo.example")]
    public void Not_suspicious_when_domain_is_trusted_or_name_does_not_match(string name, string address)
    {
        Classifier.Classify(Email(name, address, "Hola", "Hola")).Suspicious.Should().BeFalse();
    }

    [Fact]
    public void Real_config_file_loads_and_is_valid()
    {
        var config = RulesConfigLoader.Load(RepoPaths.RulesFile);

        config.TrustedSenders.Should().NotBeEmpty();
        config.Keywords.Keys.Should().Contain(["Advertising", "Purchases", "Financial", "Education"]);
        config.MinEvidence.Should().BePositive();
    }

    [Theory]
    [InlineData("""{ "minEvidence": 0, "trustedSenders": {}, "kindWeights": {}, "keywords": {} }""")]
    [InlineData("""{ "minEvidence": 3, "trustedSenders": { "a.example": { "organization": "", "kind": "bank" } }, "kindWeights": {}, "keywords": {} }""")]
    [InlineData("""{ "minEvidence": 3, "trustedSenders": { "a.example": { "organization": "A", "kind": "castle" } }, "kindWeights": {}, "keywords": {} }""")]
    [InlineData("""{ "minEvidence": 3, "trustedSenders": {}, "kindWeights": {}, "keywords": { "Advertising": { "subject": [ { "term": " ", "weight": 1 } ], "body": [] } } }""")]
    [InlineData("""{ "minEvidence": 3, "trustedSenders": {}, "kindWeights": {}, "keywords": { "Advertising": { "subject": [ { "term": "x", "weight": -1 } ], "body": [] } } }""")]
    [InlineData("""{ "minEvidence": 3, "trustedSenders": {}, "kindWeights": {}, "keywords": { " ": { "subject": [], "body": [] } } }""")]
    public void Invalid_config_is_rejected(string json)
    {
        var act = () => RulesConfigLoader.Parse(json);

        act.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void Rules_for_a_category_name_that_is_not_active_are_ignored()
    {
        // Advertising archived: its keywords no longer score, and nothing is ever returned for it.
        var withoutAds = new CategorySet(DemoCategories.Set.Active.Where(c => c.Id != DemoCategories.AdvertisingId));
        var classifier = new RuleClassifier(Config, withoutAds);

        var result = classifier.Classify(Email("Tienda", "news@otra.example", "Gran descuento", "Cancela tu suscripción aquí. Cupos limitados."));

        result.CategoryId.Should().BeNull();
        result.MatchedRules.Should().BeEmpty();
    }

    [Fact]
    public void Statement_gate_follows_the_extraction_type_not_the_name()
    {
        // The statement category renamed: the gate still applies, because it follows ExtractionType.
        var renamed = new CategorySet(DemoCategories.Set.Active.Select(c =>
            c.Id == DemoCategories.FinancialId ? c with { Name = "Banca" } : c));
        var config = RulesConfigLoader.Parse("""
            {
              "minEvidence": 3.0,
              "trustedSenders": {},
              "kindWeights": {},
              "keywords": { "Banca": { "subject": [ { "term": "extracto", "weight": 4 } ], "body": [] } }
            }
            """);

        var result = new RuleClassifier(config, renamed).Classify(Email("Reportes", "x@otro.example", "Tu extracto", "Hola"));

        result.CategoryId.Should().BeNull();
        result.MatchedRules.Should().Contain(RuleClassifier.StatementGateRule).And.Contain($"subject:{DemoCategories.FinancialId}:'extracto'+4");
    }
}
