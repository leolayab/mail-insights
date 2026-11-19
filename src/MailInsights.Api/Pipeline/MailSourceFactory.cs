using MailInsights.Core;
using MailInsights.Mcp;
using Microsoft.Extensions.Options;

namespace MailInsights.Api.Pipeline;

/// <summary>Creates the mail source for one run.</summary>
public interface IMailSourceFactory
{
    IMailSource Create();
}

/// <summary>
/// A fresh read-only <see cref="JsonFolderMailSource"/> per run, so emails added to the folder while the API runs
/// are seen by the next run (the source caches its folder once loaded).
/// </summary>
public sealed class JsonFolderMailSourceFactory(IOptions<MailOptions> options, IHostEnvironment environment, ILoggerFactory loggerFactory)
    : IMailSourceFactory
{
    public IMailSource Create() => new JsonFolderMailSource(
        Path.GetFullPath(options.Value.DataPath, environment.ContentRootPath),
        loggerFactory.CreateLogger<JsonFolderMailSource>());
}
