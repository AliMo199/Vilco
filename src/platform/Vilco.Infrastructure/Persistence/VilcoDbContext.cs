using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Vilco.Application.Common;
using Vilco.Domain.Analysis;
using Vilco.Domain.Blueprints;
using Vilco.Domain.Codebases;
using Vilco.Domain.DesignAssets;
using Vilco.Domain.Generation;
using Vilco.Domain.Jobs;
using Vilco.Domain.Operations;
using Vilco.Domain.Organizations;
using Vilco.Domain.Projects;
using Vilco.Domain.Requirements;
using Vilco.Infrastructure.Identity;

namespace Vilco.Infrastructure.Persistence;

public sealed class VilcoDbContext(DbContextOptions<VilcoDbContext> options)
    : IdentityUserContext<ApplicationUser, Guid>(options), IVilcoDbContext
{
    public DbSet<Organization> Organizations => Set<Organization>();

    public DbSet<AiConnection> AiConnections => Set<AiConnection>();

    public DbSet<Project> Projects => Set<Project>();

    public DbSet<DesignAsset> DesignAssets => Set<DesignAsset>();

    public DbSet<AssetVariant> AssetVariants => Set<AssetVariant>();

    public DbSet<DesignAnalysisRun> AnalysisRuns => Set<DesignAnalysisRun>();

    public DbSet<DesignScreen> DesignScreens => Set<DesignScreen>();

    public DbSet<DesignElement> DesignElements => Set<DesignElement>();

    public DbSet<DesignToken> DesignTokens => Set<DesignToken>();

    public DbSet<ScreenLink> ScreenLinks => Set<ScreenLink>();

    public DbSet<AnalysisArtifact> AnalysisArtifacts => Set<AnalysisArtifact>();

    public DbSet<ModelExecution> ModelExecutions => Set<ModelExecution>();

    public DbSet<RequirementQuestion> RequirementQuestions => Set<RequirementQuestion>();

    public DbSet<ProjectRequirement> Requirements => Set<ProjectRequirement>();

    public DbSet<RequirementDecision> RequirementDecisions => Set<RequirementDecision>();

    public DbSet<ProjectBlueprint> Blueprints => Set<ProjectBlueprint>();

    public DbSet<BlueprintVersion> BlueprintVersions => Set<BlueprintVersion>();

    public DbSet<ProjectGeneration> Generations => Set<ProjectGeneration>();

    public DbSet<GenerationCheck> GenerationChecks => Set<GenerationCheck>();

    public DbSet<GenerationCapture> GenerationCaptures => Set<GenerationCapture>();

    public DbSet<QualityIssue> QualityIssues => Set<QualityIssue>();

    public DbSet<CodeVersion> CodeVersions => Set<CodeVersion>();

    public DbSet<CodeChange> CodeChanges => Set<CodeChange>();

    public DbSet<UsageRecord> UsageRecords => Set<UsageRecord>();

    public DbSet<PlatformJob> Jobs => Set<PlatformJob>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQL Server drops DateTimeKind, so restore UTC on every read.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<OrganizationRole>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<AiProviderKind>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<ProjectKind>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<CodeVersionStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<CodeChangeStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<CodeChangeStage>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<ProjectStatus>().HaveConversion<string>().HaveMaxLength(30);
        configurationBuilder.Properties<GenerationScope>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<AssetProcessingStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<AssetVariantKind>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<AnalysisMode>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<AnalysisRunStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<ScreenStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<EvidenceStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<ReviewStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<QuestionStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<RequirementType>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<RequirementPriority>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<BlueprintStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<GenerationStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<GenerationStage>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<RepairOutcome>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<QualitySeverity>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<CheckStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<JobStatus>().HaveConversion<string>().HaveMaxLength(20);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ApplicationUser>(user =>
        {
            user.ToTable("Users");
            user.Property(entity => entity.DisplayName).HasMaxLength(ApplicationUser.DisplayNameMaxLength);
            user.HasIndex(entity => entity.NormalizedEmail).IsUnique().HasFilter("[NormalizedEmail] IS NOT NULL");
        });
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("UserClaims");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("UserLogins");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("UserTokens");

        builder.Entity<Organization>(organization =>
        {
            organization.Property(entity => entity.Id).ValueGeneratedNever();
            organization.Property(entity => entity.Name).HasMaxLength(Organization.NameMaxLength);
            organization.Property(entity => entity.RowVersion).IsRowVersion();
            organization.HasQueryFilter(entity => entity.DeletedAtUtc == null);
            organization.HasMany(entity => entity.Members)
                .WithOne()
                .HasForeignKey(member => member.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);
            organization.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(entity => entity.CreatedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<OrganizationMember>(member =>
        {
            member.ToTable("OrganizationMembers");
            member.HasKey(entity => new { entity.OrganizationId, entity.UserId });
            member.HasIndex(entity => entity.UserId);
            member.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(entity => entity.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<AiConnection>(connection =>
        {
            connection.HasKey(entity => entity.OrganizationId);
            connection.Property(entity => entity.Model).HasMaxLength(AiConnection.ModelMaxLength);
            connection.Property(entity => entity.BaseUrl).HasMaxLength(AiConnection.BaseUrlMaxLength);
            connection.Property(entity => entity.ProtectedKey).HasMaxLength(4000);
            connection.Property(entity => entity.InputPrice).HasPrecision(10, 4);
            connection.Property(entity => entity.OutputPrice).HasPrecision(10, 4);
            connection.Property(entity => entity.RowVersion).IsRowVersion();
            connection.HasOne<Organization>()
                .WithMany()
                .HasForeignKey(entity => entity.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Project>(project =>
        {
            project.Property(entity => entity.Id).ValueGeneratedNever();
            project.Property(entity => entity.Name).HasMaxLength(Project.NameMaxLength);
            project.Property(entity => entity.Description).HasMaxLength(Project.DescriptionMaxLength);
            project.Property(entity => entity.RowVersion).IsRowVersion();

            // Deleted projects are invisible unless a query asks for them.
            project.HasQueryFilter(entity => entity.DeletedAtUtc == null);
            project.HasIndex(entity => entity.DeletedAtUtc).HasFilter("[DeletedAtUtc] IS NOT NULL");
            project.HasIndex(entity => new { entity.OrganizationId, entity.UpdatedAtUtc });
            project.HasOne<Organization>()
                .WithMany()
                .HasForeignKey(entity => entity.OrganizationId)
                .OnDelete(DeleteBehavior.Restrict);
            project.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(entity => entity.CreatedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<DesignAsset>(asset =>
        {
            asset.Property(entity => entity.Id).ValueGeneratedNever();
            asset.Property(entity => entity.OriginalFileName).HasMaxLength(DesignAsset.FileNameMaxLength);
            asset.Property(entity => entity.MediaType).HasMaxLength(50);
            asset.Property(entity => entity.Sha256).HasMaxLength(64).IsUnicode(false).IsFixedLength();
            asset.Property(entity => entity.StorageKey).HasMaxLength(300);
            asset.Property(entity => entity.RowVersion).IsRowVersion();
            asset.HasIndex(entity => new { entity.ProjectId, entity.Sha256 })
                .IsUnique()
                .HasFilter("[DeletedAtUtc] IS NULL");
            asset.HasIndex(entity => new { entity.ProjectId, entity.CreatedAtUtc });
            asset.HasOne<Project>()
                .WithMany()
                .HasForeignKey(entity => entity.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);
            asset.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(entity => entity.UploadedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        AnalysisModel.Configure(builder);
        BlueprintModel.Configure(builder);
        GenerationModel.Configure(builder);
        CodeModel.Configure(builder);

        builder.Entity<PlatformJob>(job =>
        {
            job.ToTable("PlatformJobs");
            job.Property(entity => entity.Id).ValueGeneratedNever();
            job.Property(entity => entity.Type).HasMaxLength(60);
            job.Property(entity => entity.IdempotencyKey).HasMaxLength(200);
            job.Property(entity => entity.LeaseOwner).HasMaxLength(100);
            job.Property(entity => entity.FailureCode).HasMaxLength(60);
            job.Property(entity => entity.FailureSummary).HasMaxLength(PlatformJob.FailureSummaryMaxLength);
            job.Property(entity => entity.CorrelationId).HasMaxLength(64);
            job.Property(entity => entity.RowVersion).IsRowVersion();
            job.HasIndex(entity => entity.IdempotencyKey).IsUnique();
            job.HasIndex(entity => new { entity.Status, entity.AvailableAtUtc });
            job.HasIndex(entity => new { entity.ProjectId, entity.CreatedAtUtc });
            job.HasIndex(entity => entity.CompletedAtUtc);
            job.HasOne<Project>()
                .WithMany()
                .HasForeignKey(entity => entity.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<OutboxMessage>(message =>
        {
            message.Property(entity => entity.Id).ValueGeneratedNever();
            message.Property(entity => entity.Type).HasMaxLength(100);
            message.Property(entity => entity.CorrelationId).HasMaxLength(64);
            message.Property(entity => entity.LastError).HasMaxLength(OutboxMessage.LastErrorMaxLength);
            message.HasIndex(entity => entity.NextAttemptAtUtc).HasFilter("[DispatchedAtUtc] IS NULL");
            message.HasIndex(entity => entity.DispatchedAtUtc);
        });

        // No foreign keys: what was used stays known after the project is gone.
        builder.Entity<UsageRecord>(record =>
        {
            record.Property(entity => entity.Id).ValueGeneratedNever();
            record.Property(entity => entity.Operation).HasMaxLength(40);
            record.Property(entity => entity.EstimatedCostUsd).HasPrecision(12, 6);
            record.HasIndex(entity => new { entity.OrganizationId, entity.OccurredAtUtc });
        });

        // No foreign keys: audit history must survive deletion of the things it describes.
        builder.Entity<AuditEvent>(entry =>
        {
            entry.Property(entity => entity.Id).ValueGeneratedNever();
            entry.Property(entity => entity.Action).HasMaxLength(100);
            entry.Property(entity => entity.ResourceType).HasMaxLength(60);
            entry.Property(entity => entity.CorrelationId).HasMaxLength(64);
            entry.Property(entity => entity.MetadataJson).HasMaxLength(2000);
            entry.HasIndex(entity => new { entity.ProjectId, entity.OccurredAtUtc });
            entry.HasIndex(entity => new { entity.OrganizationId, entity.OccurredAtUtc });
            entry.HasIndex(entity => entity.OccurredAtUtc);
        });
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        value => value,
        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
}

/// <summary>Used only by the EF Core command-line tools.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<VilcoDbContext>
{
    public VilcoDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__Vilco")
            ?? "Server=(localdb)\\MSSQLLocalDB;Database=VilcoDev;Integrated Security=true;TrustServerCertificate=true";
        return new VilcoDbContext(
            new DbContextOptionsBuilder<VilcoDbContext>().UseSqlServer(connection).Options);
    }
}
