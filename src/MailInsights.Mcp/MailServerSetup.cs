using MailInsights.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailInsights.Mcp;

/// <summary>Shared server registration: Program adds stdio, integration tests add in-memory streams.</summary>
public static class MailServerSetup
{
    public static IMcpServerBuilder AddMailServer(this IServiceCollection services, string dataPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataPath);

        services.AddSingleton<IMailSource>(sp =>
            new JsonFolderMailSource(dataPath, sp.GetRequiredService<ILogger<JsonFolderMailSource>>()));

        return services
            .AddMcpServer()
            .WithToolsFromAssembly(typeof(MailServerSetup).Assembly);
    }
}
