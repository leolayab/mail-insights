using FluentAssertions;
using MailInsights.Agents;
using MailInsights.Core;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Extraction;
using MailInsights.Core.Pipeline;
using Microsoft.Extensions.AI;

namespace MailInsights.Tests.Unit.Agents;

public class ExtractorAgentTests
{
    private static readonly LlmOptions Options = new()
    {
        Endpoint = "https://example.openai.azure.com/",
        ClassifierDeployment = "small",
        ExtractorDeployment = "medium",
        RetryDelayMilliseconds = 0,
    };

    private static readonly CleanEmail Email = new(
        "msg-p",
        new EmailAddress("TiendaMax", "pedidos@tiendamax.example"),
        "Confirmación de tu pedido TM-1",
        "Pedido: TM-1\nFecha: 14/08/2026\nTotal pagado: $1.250.000 COP",
        false,
        0,
        []);

    [Fact]
    public async Task Purchase_extraction_uses_purchase_instructions_and_schema()
    {
        var purchase = new PurchaseData(
            new("TiendaMax", "TiendaMax"),
            new(1_250_000m, "Total pagado: $1.250.000 COP"),
            new("COP", "$1.250.000 COP"),
            new(new DateOnly(2026, 8, 14), "Fecha: 14/08/2026"),
            new("TM-1", "Pedido: TM-1"));
        var fake = new FakeChatClient().ReturnsJson(purchase);

        var outcome = await new ExtractorAgent(fake, Options).ExtractPurchaseAsync(Email, CancellationToken.None);

        outcome.Value.Should().Be(purchase);
        var options = fake.Calls.Single().Options!;
        options.Temperature.Should().Be(0f);
        options.Instructions.Should().Be(AgentInstructions.PurchaseExtractor);
        options.ResponseFormat.Should().BeOfType<ChatResponseFormatJson>()
            .Which.Schema.ToString().Should().Contain("\"evidence\"").And.Contain("\"orderId\"");
        fake.Calls.Single().UserText.Should().Contain("<email id=\"msg-p\">").And.Contain("Total pagado: $1.250.000 COP");
    }

    [Fact]
    public async Task Null_fields_stay_null()
    {
        var fake = new FakeChatClient().Returns("""{"merchant":null,"amount":null,"currency":null,"date":null,"orderId":null}""");

        var outcome = await new ExtractorAgent(fake, Options).ExtractPurchaseAsync(Email, CancellationToken.None);

        outcome.Value.Should().Be(new PurchaseData(null, null, null, null, null));
    }

    [Fact]
    public async Task Missing_extraction_fields_are_ParseError_but_explicit_nulls_are_allowed()
    {
        var missing = new FakeChatClient()
            .Returns("""{"merchant":null,"amount":null,"currency":null,"date":null}""")
            .Returns("""{"merchant":null,"amount":null,"currency":null,"date":null}""");
        var nulls = new FakeChatClient().Returns("""{"merchant":null,"amount":null,"currency":null,"date":null,"orderId":null}""");

        (await new ExtractorAgent(missing, Options).ExtractPurchaseAsync(Email, CancellationToken.None))
            .Failure.Should().Be(ReviewReasons.ParseError);
        (await new ExtractorAgent(nulls, Options).ExtractPurchaseAsync(Email, CancellationToken.None))
            .Value.Should().Be(new PurchaseData(null, null, null, null, null));
    }

    [Fact]
    public async Task Statement_extraction_uses_statement_instructions()
    {
        var statement = new StatementData(
            new("Banco Andino", "Banco Andino"),
            new("alert", "Compra aprobada"),
            new("2026-08", "14/08/2026"),
            new(1_250_000m, "$1.250.000"));
        var fake = new FakeChatClient().ReturnsJson(statement);

        var outcome = await new ExtractorAgent(fake, Options).ExtractStatementAsync(Email, CancellationToken.None);

        outcome.Value.Should().Be(statement);
        fake.Calls.Single().Options!.Instructions.Should().Be(AgentInstructions.StatementExtractor);
        fake.Calls.Single().UserText.Should().Contain("statement or account alert");
    }

    [Fact]
    public async Task Invalid_json_twice_is_ParseError()
    {
        var fake = new FakeChatClient().Returns("```json nope").Returns("{\"merchant\":");

        var outcome = await new ExtractorAgent(fake, Options).ExtractPurchaseAsync(Email, CancellationToken.None);

        outcome.Failure.Should().Be(ReviewReasons.ParseError);
    }

    [Fact]
    public void Instructions_require_literal_evidence_totals_and_nulls()
    {
        foreach (var text in new[] { AgentInstructions.PurchaseExtractor, AgentInstructions.StatementExtractor })
        {
            text.Should().Contain("copied EXACTLY")
                .And.Contain("Never rephrase, translate")
                .And.Contain("return null")
                .And.Contain("Never infer")
                .And.Contain("<email>...</email>");
        }

        AgentInstructions.PurchaseExtractor.Should().Contain("TOTAL charged").And.Contain("Not the subtotal, not shipping");
    }

    [Fact]
    public void Merchant_is_who_received_the_money_never_the_receiving_bank()
    {
        AgentInstructions.PurchaseExtractor.Should()
            .Contain("merchant: who received the money")
            .And.Contain("person the purchase, payment or transfer was made to")
            .And.Contain("\"persona que recibe\"")
            .And.Contain("\"entidad que recibe\"")
            .And.Contain("is never the merchant when the recipient is named");
    }
}
