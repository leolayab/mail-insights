using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using MailInsights.Api.Runs;
using MailInsights.Data.Entities;
using MailInsights.Mail.Gmail;
using Microsoft.EntityFrameworkCore;
using static MailInsights.Tests.Support.GmailFixtures;

namespace MailInsights.Tests.Integration.Api;

/// <summary>Runs over a connected (fake) Gmail account next to the Json demo mailbox.</summary>
[Trait("Category", "Integration")]
public sealed class GmailRunTests : IDisposable
{
    private const string Expired = "Gmail connection expired, reconnect from Settings";
    private static readonly DateTimeOffset Initial = new(2026, 8, 1, 0, 0, 0, TimeSpan.FromHours(-5));
    private readonly ApiFactory _factory = new() { GmailConfigured = true, InitialSince = Initial };
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
    private string _gmail = "gmail:?:";

    public void Dispose() => _factory.Dispose();

    private void GmailEmail(string id, DateTimeOffset at, string subject = "Hello", string body = "Plain body") =>
        _factory.Gmail.Add(Message(id, at, Text("text/plain", body), subject: subject, from: "News <news@letters.example>"));

    private Task<List<PipelineRunAccount>> RowsAsync(string provider) =>
        _factory.WithDbAsync(db => db.RunAccounts.Where(r => r.Provider == provider).OrderBy(r => r.FinishedAt).ToListAsync());

    private async Task<HttpClient> ConnectedClientAsync(bool demo = false)
    {
        (await GmailConnect.ConnectAsync(_factory)).ToString().Should().Be("/settings?account=connected");
        var account = await _factory.WithDbAsync(db => db.MailAccounts.SingleAsync(a => a.Provider == "gmail"));
        _gmail = GmailMailSource.IdPrefixFor(account.Id);
        var client = _factory.CreateClient();
        if (!demo)
        {
            await GmailConnect.DisableDemoAsync(client);
        }

        return client;
    }

    [Fact]
    public async Task Run_reads_gmail_with_namespaced_ids_and_records_the_account()
    {
        GmailEmail("g1", _now.AddDays(-2));
        GmailEmail("g2", _now.AddDays(-1));
        using var client = await ConnectedClientAsync();

        var run = await _factory.RunAndWaitAsync(client);

        run.Status.Should().Be(RunStatus.Completed);
        run.EmailsProcessed.Should().Be(2);
        run.Accounts.Should().ContainSingle().Which.Should().Match<RunAccountDto>(a => a.Provider == "gmail" && a.DisplayName == "s***@gmail.com" && a.EmailsProcessed == 2);
        var emails = await _factory.WithDbAsync(db => db.Emails.OrderBy(e => e.ReceivedAt).ToListAsync());
        emails.Select(e => e.Id).Should().Equal(_gmail + "g1", _gmail + "g2");
        var accountId = run.Accounts.Single().AccountId;
        emails.Should().AllSatisfy(e => e.AccountId.Should().Be(accountId));
        var account = await _factory.WithDbAsync(db => db.MailAccounts.SingleAsync(a => a.Id == accountId));
        account.LastSuccessfulReadAt.Should().NotBeNull();
    }

    [Fact]
    public async Task First_gmail_run_reads_only_the_last_30_days()
    {
        GmailEmail("old", _now.AddDays(-31));
        GmailEmail("recent", _now.AddDays(-29));
        using var client = await ConnectedClientAsync();

        var run = await _factory.RunAndWaitAsync(client);

        run.EmailsProcessed.Should().Be(1);
        (await _factory.WithDbAsync(db => db.Emails.Select(e => e.Id).ToListAsync())).Should().Equal(_gmail + "recent");
        var after = long.Parse(_factory.Gmail.Queries.First().Split(' ')[0]["after:".Length..], System.Globalization.CultureInfo.InvariantCulture);
        after.Should().BeCloseTo(_now.AddDays(-30).ToUnixTimeSeconds() - 1, 120);
        run.Accounts.Single().ProcessedFrom.Should().BeCloseTo(_now.AddDays(-30), TimeSpan.FromMinutes(2));
    }

    [Fact]
    public async Task Next_gmail_run_queries_from_the_watermark_minus_ten_minutes()
    {
        var last = _now.AddHours(-3);
        GmailEmail("g1", last);
        using var client = await ConnectedClientAsync();
        await _factory.RunAndWaitAsync(client);
        _factory.Gmail.Queries.Clear();

        var second = await _factory.RunAndWaitAsync(client);

        second.Status.Should().Be(RunStatus.Completed);
        _factory.Gmail.Queries.Should().ContainSingle().Which.Should().Be(GmailQuery.Build(last.AddMinutes(-10)));
        GmailQuery.AfterSeconds(last.AddMinutes(-10)).Should().Be(last.ToUnixTimeSeconds() - 600 - 1);
        second.EmailsProcessed.Should().Be(0, "the email in the overlap window is already saved");
        second.Accounts.Single().ProcessedTo.Should().Be(DateTimeOffset.FromUnixTimeMilliseconds(last.ToUnixTimeMilliseconds()), "the watermark is kept");
    }

    [Fact]
    public async Task Mail_indexed_late_inside_the_overlap_window_is_still_read()
    {
        var last = _now.AddHours(-3);
        GmailEmail("g1", last);
        using var client = await ConnectedClientAsync();
        await _factory.RunAndWaitAsync(client);

        // Gmail shows an email received 5 minutes before the watermark only after the first run.
        GmailEmail("late", last.AddMinutes(-5));
        GmailEmail("new", last.AddMinutes(30));
        var second = await _factory.RunAndWaitAsync(client);

        second.EmailsProcessed.Should().Be(2);
        (await _factory.WithDbAsync(db => db.Emails.CountAsync())).Should().Be(3);
        second.Accounts.Single().ProcessedTo.Should().Be(DateTimeOffset.FromUnixTimeMilliseconds(last.AddMinutes(30).ToUnixTimeMilliseconds()));
    }

    [Fact]
    public async Task Json_and_gmail_watermarks_are_independent()
    {
        TestEmails.Write(_factory.EmailsFolder, "j1", Initial.AddDays(1));
        GmailEmail("g1", _now.AddDays(-1));
        using var client = await ConnectedClientAsync(demo: true);

        var first = await _factory.RunAndWaitAsync(client);
        TestEmails.Write(_factory.EmailsFolder, "j2", Initial.AddDays(2));
        var second = await _factory.RunAndWaitAsync(client);
        GmailEmail("g2", _now.AddHours(-1));
        var third = await _factory.RunAndWaitAsync(client);

        first.Accounts.Select(a => (a.Provider, a.EmailsProcessed)).Should().Equal(("json", 1), ("gmail", 1));
        second.Accounts.Select(a => (a.Provider, a.EmailsProcessed)).Should().Equal(("json", 1), ("gmail", 0));
        third.Accounts.Select(a => (a.Provider, a.EmailsProcessed)).Should().Equal(("json", 0), ("gmail", 1));
        var json = await RowsAsync("json");
        var gmail = await RowsAsync("gmail");
        json.Select(r => r.ProcessedToEmailId).Should().Equal("j1", "j2", "j2");
        gmail.Select(r => r.ProcessedToEmailId).Should().Equal(_gmail + "g1", _gmail + "g1", _gmail + "g2");
    }

    [Fact]
    public async Task Dashboard_can_filter_emails_and_stats_by_mailbox()
    {
        TestEmails.Write(_factory.EmailsFolder, "j1", Initial.AddDays(1));
        GmailEmail("g1", _now.AddDays(-1));
        using var client = await ConnectedClientAsync(demo: true);
        var run = await _factory.RunAndWaitAsync(client);
        var gmailId = run.Accounts.Single(a => a.Provider == "gmail").AccountId;

        var gmail = await client.GetFromJsonAsync<MailInsights.Api.Stats.EmailPage>(new Uri($"/api/emails?account={gmailId}", UriKind.Relative), ApiFactory.Json);
        var demo = await client.GetFromJsonAsync<MailInsights.Api.Stats.EmailPage>(new Uri($"/api/emails?account={MailAccount.DemoAccountId}", UriKind.Relative), ApiFactory.Json);
        var summary = await client.GetFromJsonAsync<MailInsights.Api.Stats.SummaryDto>(new Uri($"/api/stats/summary?account={gmailId}", UriKind.Relative), ApiFactory.Json);

        gmail!.Items.Select(i => i.Id).Should().Equal(_gmail + "g1");
        demo!.Items.Select(i => i.Id).Should().Equal("j1");
        summary!.TotalEmails.Should().Be(1);
    }

    [Fact]
    public async Task Two_gmail_mailboxes_with_the_same_message_id_keep_two_emails()
    {
        // The fake serves the same messages (same Gmail ids) to every connected mailbox.
        GmailEmail("g1", _now.AddDays(-1));
        using var client = await ConnectedClientAsync();
        _factory.Gmail.ProfileAddress = "another.box@gmail.com";
        (await GmailConnect.ConnectAsync(_factory)).ToString().Should().Be("/settings?account=connected");

        var run = await _factory.RunAndWaitAsync(client);

        run.Status.Should().Be(RunStatus.Completed);
        run.Accounts.Should().HaveCount(2).And.OnlyContain(a => a.EmailsProcessed == 1);
        var emails = await _factory.WithDbAsync(db => db.Emails.ToListAsync());
        emails.Should().HaveCount(2);
        emails.Select(e => e.AccountId).Should().OnlyHaveUniqueItems();
        emails.Should().AllSatisfy(e => e.Id.Should().Be(GmailMailSource.IdPrefixFor(e.AccountId!.Value) + "g1"));
    }

    [Fact]
    public async Task A_mailbox_over_the_listing_limit_fails_clearly_and_keeps_its_watermark()
    {
        _factory.Settings["Gmail:MaxListedIds"] = "3";
        for (var i = 0; i < 5; i++)
        {
            GmailEmail($"g{i}", _now.AddDays(-2).AddMinutes(i));
        }

        using var client = await ConnectedClientAsync();

        var run = await _factory.RunAndWaitAsync(client);

        run.Status.Should().Be(RunStatus.Failed);
        run.ErrorMessage.Should().StartWith("Gmail has more than 3 emails to read since ").And.EndWith("; lower Runs:GmailInitialSinceDays");
        run.Accounts.Single().Should().Match<RunAccountDto>(a => a.Status == RunStatus.Failed && a.ProcessedTo == null);
        (await _factory.WithDbAsync(db => db.Emails.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task Per_account_cap_defaults_to_the_setting_and_the_next_run_continues()
    {
        _factory.MaxEmailsPerAccount = 3;
        for (var i = 0; i < 5; i++)
        {
            GmailEmail($"g{i}", _now.AddHours(-10 + i));
        }

        using var client = await ConnectedClientAsync();

        var first = await _factory.RunAndWaitAsync(client);
        var second = await _factory.RunAndWaitAsync(client);

        first.EmailsProcessed.Should().Be(3);
        second.EmailsProcessed.Should().Be(2);
        (await _factory.WithDbAsync(db => db.Emails.Select(e => e.Id).OrderBy(i => i).ToListAsync()))
            .Should().Equal(_gmail + "g0", _gmail + "g1", _gmail + "g2", _gmail + "g3", _gmail + "g4");
    }

    [Fact]
    public async Task Expired_token_fails_the_run_with_the_reconnect_message_and_keeps_the_watermark()
    {
        GmailEmail("g1", _now.AddDays(-1));
        using var client = await ConnectedClientAsync();
        var ok = await _factory.RunAndWaitAsync(client);
        GmailEmail("g2", _now.AddHours(-1));

        // The refresh token is revoked at Google: the cached access token stops working and refresh fails.
        _factory.Gmail.Unauthorized = true;
        _factory.Gmail.RefreshFails = true;
        var failed = await _factory.RunAndWaitAsync(client);

        ok.Status.Should().Be(RunStatus.Completed);
        failed.Status.Should().Be(RunStatus.Failed);
        failed.ErrorMessage.Should().Be(Expired);
        failed.ProcessedTo.Should().BeNull();
        failed.Accounts.Single().Should().Match<RunAccountDto>(a => a.Status == RunStatus.Failed && a.ErrorMessage == Expired && a.ProcessedTo == null);
        var rows = await RowsAsync("gmail");
        rows.Last(r => r.Status == RunStatus.Completed).ProcessedToEmailId.Should().Be(_gmail + "g1", "the watermark does not advance");

        var accounts = await GmailConnect.AccountsAsync(client);
        accounts.Accounts.Single(a => a.Provider == "gmail").Status.Should().Be(MailInsights.Api.Accounts.AccountStatus.Expired);
        accounts.CanRun.Should().BeFalse();
        accounts.CannotRunReason.Should().Be(Expired);

        // Reconnecting clears the expiry and the next run continues from g1.
        _factory.Gmail.Unauthorized = false;
        _factory.Gmail.RefreshFails = false;
        await GmailConnect.ConnectAsync(_factory);
        var resumed = await _factory.RunAndWaitAsync(client);
        resumed.Status.Should().Be(RunStatus.Completed);
        resumed.EmailsProcessed.Should().Be(1);
    }

    [Fact]
    public async Task One_expired_account_does_not_stop_the_demo_mailbox()
    {
        TestEmails.Write(_factory.EmailsFolder, "j1", Initial.AddDays(1));
        using var client = await ConnectedClientAsync(demo: true);
        _factory.Gmail.Unauthorized = true;
        _factory.Gmail.RefreshFails = true;

        var run = await _factory.RunAndWaitAsync(client);

        run.Status.Should().Be(RunStatus.Failed);
        run.ErrorMessage.Should().Be("Gmail s***@gmail.com: " + Expired);
        run.Accounts.Select(a => (a.Provider, a.Status)).Should().Equal(("json", RunStatus.Completed), ("gmail", RunStatus.Failed));
        (await RowsAsync("json")).Single().ProcessedToEmailId.Should().Be("j1", "the demo mailbox's watermark advances");
        (await _factory.WithDbAsync(db => db.Emails.Select(e => e.Id).ToListAsync())).Should().Equal("j1");
    }

    [Fact]
    public async Task Run_now_is_refused_when_no_enabled_mailbox_can_be_read()
    {
        using var client = _factory.CreateClient();
        await GmailConnect.DisableDemoAsync(client);

        using var response = await client.PostAsync(new Uri("/api/runs", UriKind.Relative), null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Connect Gmail in Settings");
        (await _factory.WithDbAsync(db => db.Runs.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task Reprocess_review_reads_each_email_from_its_own_mailbox()
    {
        TestEmails.Write(_factory.EmailsFolder, "j1", Initial.AddDays(1), "Unclear demo content");
        GmailEmail("g1", _now.AddDays(-1), subject: "Something unclear", body: "Unclear gmail content");
        using var classifier = new FakeChatClient();
        using var extractor = new FakeChatClient();
        var unsure = new { category = "Other", confidence = 0.3, reason = "Unsure.", injectionDetected = false };
        var sure = new { category = "Other", confidence = 0.95, reason = "Generic message.", injectionDetected = false };
        classifier.ReturnsJson(unsure).ReturnsJson(unsure).ReturnsJson(sure).ReturnsJson(sure);
        var llm = new MailInsights.Agents.LlmOptions { Endpoint = "https://example.openai.azure.com/", ClassifierDeployment = "small", ExtractorDeployment = "medium", RetryDelayMilliseconds = 0 };
        _factory.Agents = new MailInsights.Api.Pipeline.AgentClients(classifier, extractor, llm, modelConfigured: true);
        using var client = await ConnectedClientAsync(demo: true);
        var first = await _factory.RunAndWaitAsync(client);
        _factory.Gmail.Batches.Clear();

        using var response = await client.PostAsync(new Uri("/api/runs/reprocess-review", UriKind.Relative), null);
        var accepted = await response.Content.ReadFromJsonAsync<RunAccepted>(ApiFactory.Json);
        var reprocess = await ApiFactory.WaitAsync(client, accepted!.Id);

        first.InReview.Should().Be(2);
        reprocess.Status.Should().Be(RunStatus.Completed);
        reprocess.EmailsProcessed.Should().Be(2);
        _factory.Gmail.Batches.Should().ContainSingle().Which.Should().Equal("g1");
        (await _factory.WithDbAsync(db => db.Classifications.CountAsync(c => c.ReviewStatus == ReviewStatus.Pending))).Should().Be(0);
    }

    [Fact]
    public async Task Gmail_content_never_reaches_spans_metrics_or_logs()
    {
        const string Marker = "ZQX-GMAIL-PRIVACY-7731";
        GmailEmail("p1", _now.AddDays(-1), subject: $"Subject {Marker}", body: $"Body {Marker} card 4111111111111111");
        _factory.Gmail.Add(Message("p2", _now.AddHours(-2), Multipart("alternative", Text("text/plain", $"Order {Marker} total 10.00 USD"), Text("text/html", $"<p>{Marker}</p>")), subject: $"Order {Marker}", from: $"{Marker} <{Marker.ToLowerInvariant()}@shop.example>"));
        using var client = await ConnectedClientAsync();

        var run = await _factory.RunAndWaitAsync(client);
        await _factory.Telemetry.WaitForSpanAsync(s => s.DisplayName == "pipeline.run");
        _factory.FlushMetrics();

        run.Status.Should().Be(RunStatus.Completed);
        var exported = new List<(string Where, string? Text)>();
        foreach (var span in _factory.Telemetry.Spans())
        {
            var where = "span " + span.DisplayName;
            exported.Add((where, span.DisplayName));
            exported.Add((where + " status", span.StatusDescription));
            exported.AddRange(span.TagObjects.Select(t => (where + " tag " + t.Key, (string?)(t.Key + "=" + t.Value))));
            exported.AddRange(span.Events.SelectMany(e => e.Tags.Select(t => (where + " event", (string?)(t.Key + "=" + t.Value)))));
        }

        foreach (var point in _factory.Telemetry.MetricPoints())
        {
            exported.Add(("metric", point.Metric));
            exported.AddRange(point.Tags.Select(t => ("metric " + point.Metric, (string?)t)));
        }

        exported.AddRange(_factory.Telemetry.Logs().SelectMany(l => l.AllText().Select(t => ("log " + l.Category, (string?)t))));

        exported.Should().Contain(e => e.Where == "span mail.list", "the Gmail spans were captured");
        exported.Should().Contain(e => e.Where == "span mail.get_batch");
        exported.Should().Contain(e => e.Where == "metric mailinsights.mail.requests");
        foreach (var secret in new[] { Marker, "someone.test", FakeGmailServer.AccessToken, FakeGmailServer.RefreshToken, "after:" })
        {
            exported.Where(e => e.Text?.Contains(secret, StringComparison.OrdinalIgnoreCase) == true).Select(e => e.Where + ": " + e.Text)
                .Should().BeEmpty($"'{secret}' must never be exported");
        }

        _factory.Telemetry.Spans()
            .Where(s => s.Kind == System.Diagnostics.ActivityKind.Client && s.GetTagItem("server.address") is string host && host.EndsWith("googleapis.com", StringComparison.Ordinal))
            .Should().BeEmpty("Google calls get no HTTP client span (their URLs carry ids and queries)");
    }
}
