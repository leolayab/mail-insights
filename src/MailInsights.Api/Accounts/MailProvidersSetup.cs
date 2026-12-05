using MailInsights.Api.Pipeline;
using MailInsights.Data;
using MailInsights.Mail;
using MailInsights.Mail.Gmail;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace MailInsights.Api.Accounts;

/// <summary>
/// Registers the mail providers (one line each: a new provider is a new class plus one AddSingleton here), the
/// account services, and Data Protection with its keys in the data volume.
/// </summary>
public static class MailProvidersSetup
{
    /// <summary>Named HttpClient whose primary handler does the Gmail HTTP (tests swap it for a fake).</summary>
    public const string GmailHttpClient = "gmail";

    public static WebApplicationBuilder AddMailProviders(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var configuration = builder.Configuration;

        // Gmail: client id and secret from GOOGLE_CLIENT_ID / GOOGLE_CLIENT_SECRET (.env), never from a committed file.
        services.AddOptions<GmailOptions>()
            .Bind(configuration.GetSection(GmailOptions.SectionName))
            .Configure(o =>
            {
                o.ClientId = FirstSet(o.ClientId, configuration["GOOGLE_CLIENT_ID"]);
                o.ClientSecret = FirstSet(o.ClientSecret, configuration["GOOGLE_CLIENT_SECRET"]);
                if (configuration.GetValue<int?>($"{RunsOptions.SectionName}:{nameof(RunsOptions.GmailInitialSinceDays)}") is { } days)
                {
                    o.InitialSinceDays = days;
                }
            });

        services.Configure<AccountOptions>(configuration.GetSection(AccountOptions.SectionName));
        services.AddHttpClient(OAuthClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient(GmailHttpClient)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All });

        services.AddSingleton<IMailProvider, JsonMailProvider>();
        services.AddSingleton<IMailProvider>(sp =>
        {
            var handlers = sp.GetRequiredService<IHttpMessageHandlerFactory>();
            return new GmailMailProvider(sp.GetRequiredService<IOptions<GmailOptions>>().Value, () => handlers.CreateHandler(GmailHttpClient));
        });
        services.AddSingleton<MailProviderRegistry>();

        services.AddSingleton<OAuthClient>();
        services.AddSingleton<AccountSecrets>();
        services.AddSingleton<AccessTokenCache>();
        services.AddSingleton<AccountSources>();
        services.AddScoped<MailAccountService>();

        var keys = KeysFolder(configuration, builder.Environment.ContentRootPath);
        Directory.CreateDirectory(keys);
        services.AddDataProtection()
            .SetApplicationName("MailInsights")
            .PersistKeysToFileSystem(new DirectoryInfo(keys));
        return builder;
    }

    /// <summary>
    /// Data Protection keys: DataProtection:KeysPath, or "keys" next to the database (/data/keys in Docker). Backups
    /// include these files (never the tokens), so restored addresses stay readable.
    /// </summary>
    public static string KeysFolder(IConfiguration configuration, string contentRoot)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var configured = configuration["DataProtection:KeysPath"];
        return DataSetup.KeysFolder(
            Path.GetFullPath(configuration[$"{DatabaseOptions.SectionName}:Path"] ?? DatabaseOptions.DefaultPath, contentRoot),
            string.IsNullOrWhiteSpace(configured) ? null : Path.GetFullPath(configured, contentRoot));
    }

    private static string FirstSet(string? value, string? fallback) =>
        !string.IsNullOrWhiteSpace(value) ? value.Trim() : fallback?.Trim() ?? string.Empty;
}
