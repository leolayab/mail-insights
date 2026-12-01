using MailInsights.Mcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// stdio transport: stdout carries the MCP protocol, so every log line goes to stderr.
var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

var dataPath = MailDataPath.Resolve(args, Environment.GetEnvironmentVariable);

// Mcp:MailSource=Accounts opts in to the mailboxes connected in the dashboard; the default is the Json demo dataset.
var options = McpMailOptions.FromConfiguration(builder.Configuration, dataPath);

builder.Services
    .AddMailServer(options)
    .WithStdioServerTransport();

await builder.Build().RunAsync();
