using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MailInsights.Data;

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    public const string DefaultPath = "/data/mailinsights.db";

    /// <summary>SQLite file path. In Docker it lives in the named volume mounted at /data.</summary>
    public string Path { get; set; } = DefaultPath;
}

public static class DataSetup
{
    public static string ConnectionString(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new SqliteConnectionStringBuilder
        {
            DataSource = System.IO.Path.GetFullPath(path),
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = SqliteConnectionSetup.BusyTimeoutMilliseconds / 1000,
        }.ToString();
    }

    public static void Configure(DbContextOptionsBuilder builder, string path)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .UseSqlite(ConnectionString(path))
            .AddInterceptors(new SqliteConnectionSetup());
    }

    /// <summary>Registers <see cref="AppDbContext"/> for the SQLite file at <paramref name="path"/> (its folder is created).</summary>
    public static IServiceCollection AddMailInsightsData(this IServiceCollection services, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return services.AddMailInsightsData(_ => path);
    }

    /// <summary>Same, with the path resolved from the service provider (so it can come from configuration).</summary>
    public static IServiceCollection AddMailInsightsData(this IServiceCollection services, Func<IServiceProvider, string> path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return services.AddDbContext<AppDbContext>((sp, options) =>
        {
            var file = System.IO.Path.GetFullPath(path(sp));
            var folder = System.IO.Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            Configure(options, file);
        });
    }
}
