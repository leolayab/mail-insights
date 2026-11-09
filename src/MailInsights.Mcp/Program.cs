using MailInsights.Mcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// stdio transport: stdout carries the MCP protocol, so every log line goes to stderr.
var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

var dataPath = MailDataPath.Resolve(args, Environment.GetEnvironmentVariable);

builder.Services
    .AddMailServer(dataPath)
    .WithStdioServerTransport();

await builder.Build().RunAsync();
