using MailInsights.Core.Categories;
using MailInsights.Core.Rules;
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

    public DbSet<Category> Categories => Set<Category>();

    public DbSet<AppState> AppStates => Set<AppState>();

    public DbSet<Rule> Rules => Set<Rule>();

    public DbSet<TrustedSenderEntity> TrustedSenders => Set<TrustedSenderEntity>();

    public DbSet<ClassificationSettings> ClassificationSettings => Set<ClassificationSettings>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);

        // All DateTimes are stored and read as UTC (TEXT in SQLite, which sorts and compares correctly).
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<ExtractionType>().HaveConversion<string>().HaveMaxLength(16);
        configurationBuilder.Properties<CategorySetupChoice>().HaveConversion<string>().HaveMaxLength(16);
        configurationBuilder.Properties<RuleType>().HaveConversion<string>().HaveMaxLength(24);
        configurationBuilder.Properties<SenderKind>().HaveConversion<string>().HaveMaxLength(16);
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
            e.HasIndex(x => new { x.CategoryId, x.NeedsReview });
            // Restrict: a category with classifications can only be archived, never removed.
            e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.OriginalCategory).WithMany().HasForeignKey(x => x.OriginalCategoryId).OnDelete(DeleteBehavior.Restrict);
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

        modelBuilder.Entity<Category>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(CategoryDefinition.NameMaxLength).UseCollation("NOCASE");
            e.Property(x => x.Description).HasMaxLength(CategoryDefinition.DescriptionMaxLength);
            e.Property(x => x.Color).HasMaxLength(7);
            // Unique among categories that are not deleted, case-insensitively (NOCASE): a deleted name can be reused.
            e.HasIndex(x => x.Name).IsUnique().HasFilter("\"DeletedAt\" IS NULL");
            e.HasIndex(x => new { x.IsActive, x.SortOrder });

            // Only the system fallback is created by the schema. User categories are never seeded here.
            e.HasData(new Category
            {
                Id = CategoryDefinition.OtherId,
                Name = CategoryDefinition.OtherName,
                Description = CategoryDefinition.OtherDescription,
                Color = Category.DefaultColor,
                SortOrder = 0,
                IsActive = true,
                ExtractionType = ExtractionType.None,
                IsSystem = true,
                CreatedAt = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc),
            });
        });

        modelBuilder.Entity<Rule>(e =>
        {
            // Case-sensitive (regexes depend on case). The API and imports find duplicates in C# (RuleKey): ignoring case
            // for every letter for words, domains and addresses, exactly for regexes. The index catches exact copies.
            e.Property(x => x.Value).HasMaxLength(RuleValueValidator.MaxLength);
            e.Property(x => x.Note).HasMaxLength(Rule.NoteMaxLength);
            e.HasIndex(x => new { x.CategoryId, x.Type, x.Value }).IsUnique();
            e.HasOne(x => x.Category).WithMany(x => x.Rules).HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TrustedSenderEntity>(e =>
        {
            e.ToTable("TrustedSenders");
            e.Property(x => x.Domain).HasMaxLength(RuleValueValidator.MaxLength).UseCollation("NOCASE");
            e.Property(x => x.OrganizationName).HasMaxLength(TrustedSenderEntity.OrganizationMaxLength);
            e.HasIndex(x => x.Domain).IsUnique();
        });

        modelBuilder.Entity<ClassificationSettings>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasData(new ClassificationSettings { Id = Entities.ClassificationSettings.SingletonId });
        });

        modelBuilder.Entity<AppState>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasData(new AppState { Id = AppState.SingletonId });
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
