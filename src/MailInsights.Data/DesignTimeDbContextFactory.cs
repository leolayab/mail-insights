using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MailInsights.Data;

/// <summary>Used only by `dotnet ef migrations add`; never at run time.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        DataSetup.Configure(builder, Path.Combine(Path.GetTempPath(), "mailinsights-design.db"));
        return new AppDbContext(builder.Options);
    }
}
