using MailInsights.Core;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace MailInsights.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Email> Emails => Set<Email>();

    public DbSet<Classification> Classifications => Set<Classification>();

    public DbSet<Purchase> Purchases => Set<Purchase>();

    public DbSet<Statement> Statements => Set<Statement>();

    public DbSet<PipelineRun> Runs => Set<PipelineRun>();

    public DbSet<PipelineRunAccount> RunAccounts => Set<PipelineRunAccount>();

    public DbSet<MailAccount> MailAccounts => Set<MailAccount>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);

        // All DateTimes are stored and read as UTC (TEXT in SQLite, which sorts and compares correctly).
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<EmailCategory>().HaveConversion<string>().HaveMaxLength(16);
        configurationBuilder.Properties<ReviewStatus>().HaveConversion<string>().HaveMaxLength(16);
        configurationBuilder.Properties<RunStatus>().HaveConversion<string>().HaveMaxLength(16);
        configurationBuilder.Properties<RunKind>().HaveConversion<string>().HaveMaxLength(16);
        configurationBuilder.Properties<TriggerSource>().HaveConversion<string>().HaveMaxLength(16);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<Email>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ReceivedAt);
            e.HasIndex(x => x.FromAddress);
            e.HasIndex(x => x.FromDomain);
            // No foreign key on purpose: adding one makes SQLite rebuild the whole Emails table during the upgrade.
            e.HasIndex(x => x.AccountId);
            e.HasOne(x => x.Classification).WithOne(x => x.Email).HasForeignKey<Classification>(x => x.EmailId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Purchase).WithOne(x => x.Email).HasForeignKey<Purchase>(x => x.EmailId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Statement).WithOne(x => x.Email).HasForeignKey<Statement>(x => x.EmailId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Classification>(e =>
        {
            e.HasKey(x => x.EmailId);
            e.HasIndex(x => new { x.Category, x.NeedsReview });
            e.HasIndex(x => x.ReviewStatus);
            e.Property(x => x.Source).HasMaxLength(8);
            e.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<Purchase>(e =>
        {
            e.HasIndex(x => x.EmailId).IsUnique();
            e.HasIndex(x => new { x.Currency, x.Date });
            // Merchant and order id compare case-insensitively everywhere (dedup check, review check, unique index),
            // matching the pipeline's in-run dedup, so totals never depend on run boundaries.
            e.Property(x => x.Merchant).UseCollation("NOCASE");
            e.Property(x => x.OrderId).UseCollation("NOCASE");
            e.Property(x => x.Currency).HasMaxLength(3);
            e.HasIndex(x => new { x.Merchant, x.OrderId })
                .IsUnique()
                .HasFilter("\"OrderId\" IS NOT NULL AND \"IsDuplicate\" = 0");
        });

        modelBuilder.Entity<Statement>(e =>
        {
            e.HasIndex(x => x.EmailId).IsUnique();
            e.Property(x => x.Currency).HasMaxLength(3);
        });

        modelBuilder.Entity<PipelineRun>(e =>
        {
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.StartedAt);
            e.Property(x => x.EstimatedCost).HasConversion<double?>();
            e.Property(x => x.Kind).HasDefaultValue(RunKind.NewEmails).HasSentinel(RunKind.NewEmails);
            e.Property(x => x.TraceId).HasMaxLength(32);
            e.Property(x => x.TriggeredBy).HasMaxLength(64);
            e.HasMany(x => x.Accounts).WithOne(x => x.Run).HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PipelineRunAccount>(e =>
        {
            e.HasIndex(x => new { x.AccountId, x.Status });
            e.Property(x => x.Provider).HasMaxLength(16);
            e.Property(x => x.ErrorMessage).HasMaxLength(500);
            e.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MailAccount>(e =>
        {
            e.Property(x => x.Provider).HasMaxLength(16);
            e.Property(x => x.DisplayName).HasMaxLength(128);
            e.Property(x => x.Scopes).HasMaxLength(512);
            e.HasIndex(x => x.Provider);
            e.Ignore(x => x.IsDemo);
            e.HasData(new MailAccount
            {
                Id = MailAccount.DemoAccountId,
                Provider = MailAccount.DemoProvider,
                DisplayName = "Demo mailbox (Json)",
                Enabled = true,
                CreatedAt = new DateTime(2026, 11, 21, 0, 0, 0, DateTimeKind.Utc),
            });
        });
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
}
