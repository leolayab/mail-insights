using System.IO.Pipelines;
using System.Text.Json;
using MailInsights.Mcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace MailInsights.Tests.Integration.Mcp;

/// <summary>
/// Runs the real MCP server (same registration as Program) and a real MCP client in-process,
/// connected by two in-memory pipes instead of stdin/stdout. No ports, no child processes.
/// </summary>
public sealed class McpTestServer : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly Pipe _clientToServer = new();
    private readonly Pipe _serverToClient = new();
    private IHost? _host;

    public McpClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        using var cts = new CancellationTokenSource(Timeout);

        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services
            .AddMailServer(RepoPaths.EmailsFolder)
            .WithStreamServerTransport(_clientToServer.Reader.AsStream(), _serverToClient.Writer.AsStream());
        _host = builder.Build();
        await _host.StartAsync(cts.Token);

        var transport = new StreamClientTransport(
            serverInput: _clientToServer.Writer.AsStream(),
            serverOutput: _serverToClient.Reader.AsStream());
        Client = await McpClient.CreateAsync(transport, cancellationToken: cts.Token);
    }

    public async Task DisposeAsync()
    {
        using var cts = new CancellationTokenSource(Timeout);
        if (Client is not null)
        {
            await Client.DisposeAsync();
        }

        await _clientToServer.Writer.CompleteAsync();
        await _serverToClient.Writer.CompleteAsync();
        if (_host is not null)
        {
            await _host.StopAsync(cts.Token);
            _host.Dispose();
        }
    }

    /// <summary>Calls a tool and parses its JSON text result.</summary>
    public async Task<JsonElement> CallAsync(string tool, Dictionary<string, object?>? arguments = null)
    {
        using var cts = new CancellationTokenSource(Timeout);
        var result = await Client.CallToolAsync(tool, arguments, cancellationToken: cts.Token);
        if (result.IsError == true)
        {
            throw new InvalidOperationException($"Tool {tool} returned an error: {TextOf(result)}");
        }

        return JsonDocument.Parse(TextOf(result)).RootElement.Clone();
    }

    public static string TextOf(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
}
