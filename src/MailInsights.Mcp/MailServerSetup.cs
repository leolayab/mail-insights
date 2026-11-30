using MailInsights.Core;
using MailInsights.Mail;
using MailInsights.Mail.Gmail;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailInsights.Mcp;

/// <summary>Shared server registration: Program adds stdio, integration tests add in-memory streams.</summary>
public static class MailServerSetup
{
    /// <summary>Named HttpClient for the Gmail API.</summary>
    public const string GmailHttpClient = "gmail";

    /// <summary>The Json demo dataset only (Mcp:MailSource=Json).</summary>
    public static IMcpServerBuilder AddMailServer(this IServiceCollection services, string dataPath) =>
        services.AddMailServer(new McpMailOptions { DataPath = dataPath });

    public static IMcpServerBuilder AddMailServer(this IServiceCollection services, McpMailOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.DataPath);

        services.AddSingleton<IMailSource>(sp =>
            new JsonFolderMailSource(options.DataPath, sp.GetRequiredService<ILogger<JsonFolderMailSource>>()));

        if (options.MailSource == McpMailSource.Accounts)
        {
            AddAccounts(services, options);
        }
        else
        {
            services.AddSingleton<IMailboxes, JsonMailboxes>();
        }

        return services
            .AddMcpServer()
            .WithToolsFromAssembly(typeof(MailServerSetup).Assembly);
    }

    /// <summary>
    /// Connected mailboxes: the API's database (read-only), its Data Protection key ring with the same application
    /// name, and the same providers. Key generation is DISABLED: only the API creates or rotates keys.
    /// </summary>
    private static void AddAccounts(IServiceCollection services, McpMailOptions options)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new ReadOnlyAccountStore(options.DatabasePath));

        services.AddDataProtection()
            .SetApplicationName("MailInsights")
            .PersistKeysToFileSystem(new DirectoryInfo(options.ResolvedKeysPath))
            .DisableAutomaticKeyGeneration();

        var oauthClient = services.AddHttpClient(OAuthClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30));
        var gmailClient = services.AddHttpClient(GmailHttpClient);
        if (options.GoogleHandler is { } handler)
        {
            oauthClient.ConfigurePrimaryHttpMessageHandler(handler);
            gmailClient.ConfigurePrimaryHttpMessageHandler(handler);
        }
        else
        {
            gmailClient.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All });
        }

        services.AddSingleton<IMailProvider>(sp => new DemoMailProvider(sp.GetRequiredService<IMailSource>()));
        services.AddSingleton<IMailProvider>(sp =>
        {
            var handlers = sp.GetRequiredService<IHttpMessageHandlerFactory>();
            return new GmailMailProvider(options.Gmail, () => handlers.CreateHandler(GmailHttpClient));
        });
        services.AddSingleton<MailProviderRegistry>();
        services.AddSingleton<OAuthClient>();
        services.AddSingleton<AccountSecrets>();
        services.AddSingleton<AccessTokenCache>();
        services.AddSingleton<IMailboxes, AccountMailboxes>();
    }
}
