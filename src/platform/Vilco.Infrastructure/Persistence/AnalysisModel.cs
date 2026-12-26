using Microsoft.EntityFrameworkCore;
using Vilco.Domain.Analysis;
using Vilco.Domain.DesignAssets;
using Vilco.Domain.Projects;

namespace Vilco.Infrastructure.Persistence;

internal static class AnalysisModel
{
    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<AssetVariant>(variant =>
        {
            variant.ToTable("DesignAssetVariants");
            variant.Property(entity => entity.Id).ValueGeneratedNever();
            variant.Property(entity => entity.StorageKey).HasMaxLength(320);
            variant.Property(entity => entity.MediaType).HasMaxLength(50);
            variant.HasIndex(entity => new { entity.AssetId, entity.Kind }).IsUnique();
            variant.HasOne<DesignAsset>()
                .WithMany()
                .HasForeignKey(entity => entity.AssetId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<DesignAnalysisRun>(run =>
        {
            run.ToTable("DesignAnalysisRuns");
            run.Property(entity => entity.Id).ValueGeneratedNever();
            run.Property(entity => entity.Provider).HasMaxLength(40);
            run.Property(entity => entity.Model).HasMaxLength(100);
            run.Property(entity => entity.IdempotencyKey).HasMaxLength(100);
            run.Property(entity => entity.FailureSummary).HasMaxLength(500);
            run.Property(entity => entity.RowVersion).IsRowVersion();
            run.HasIndex(entity => new { entity.ProjectId, entity.IdempotencyKey }).IsUnique();
            run.HasIndex(entity => new { entity.ProjectId, entity.CreatedAtUtc });
            run.HasOne<Project>()
                .WithMany()
                .HasForeignKey(entity => entity.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<DesignScreen>(screen =>
        {
            screen.Property(entity => entity.Id).ValueGeneratedNever();
            screen.Property(entity => entity.Name).HasMaxLength(DesignScreen.NameMaxLength);
            screen.Property(entity => entity.Purpose).HasMaxLength(DesignScreen.PurposeMaxLength);
            screen.Property(entity => entity.FailureSummary).HasMaxLength(500);
            screen.Property(entity => entity.RowVersion).IsRowVersion();
            screen.HasIndex(entity => new { entity.RunId, entity.Position });
            screen.HasIndex(entity => entity.AssetId);
            screen.HasOne<DesignAnalysisRun>()
                .WithMany()
                .HasForeignKey(entity => entity.RunId)
                .OnDelete(DeleteBehavior.Restrict);
            screen.HasOne<DesignAsset>()
                .WithMany()
                .HasForeignKey(entity => entity.AssetId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // ParentId has no foreign key, because SQL Server cannot cascade through a self-reference.
        builder.Entity<DesignElement>(element =>
        {
            element.Property(entity => entity.Id).ValueGeneratedNever();
            element.Property(entity => entity.Key).HasMaxLength(DesignElement.KeyMaxLength);
            element.Property(entity => entity.Type).HasMaxLength(40);
            element.Property(entity => entity.Name).HasMaxLength(DesignElement.NameMaxLength);
            element.Property(entity => entity.Text).HasMaxLength(DesignElement.TextMaxLength);
            element.Property(entity => entity.Confidence).HasMaxLength(10);
            element.Property(entity => entity.StyleJson).HasMaxLength(500);
            element.Property(entity => entity.RowVersion).IsRowVersion();
            element.Ignore(entity => entity.EvidenceStatus);
            element.HasIndex(entity => new { entity.ScreenId, entity.Key }).IsUnique();
            element.HasOne<DesignScreen>()
                .WithMany()
                .HasForeignKey(entity => entity.ScreenId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<DesignToken>(token =>
        {
            token.Property(entity => entity.Id).ValueGeneratedNever();
            token.Property(entity => entity.Category).HasMaxLength(20);
            token.Property(entity => entity.Name).HasMaxLength(60);
            token.Property(entity => entity.Value).HasMaxLength(DesignToken.ValueMaxLength);
            token.Property(entity => entity.RowVersion).IsRowVersion();
            token.HasIndex(entity => entity.RunId);
            token.HasOne<DesignAnalysisRun>()
                .WithMany()
                .HasForeignKey(entity => entity.RunId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ScreenLink>(link =>
        {
            link.Property(entity => entity.Id).ValueGeneratedNever();
            link.Property(entity => entity.Reason).HasMaxLength(300);
            link.Property(entity => entity.RowVersion).IsRowVersion();
            link.HasIndex(entity => entity.RunId);
            link.HasOne<DesignAnalysisRun>()
                .WithMany()
                .HasForeignKey(entity => entity.RunId)
                .OnDelete(DeleteBehavior.Restrict);
            link.HasOne<DesignScreen>()
                .WithMany()
                .HasForeignKey(entity => entity.FromScreenId)
                .OnDelete(DeleteBehavior.Restrict);
            link.HasOne<DesignScreen>()
                .WithMany()
                .HasForeignKey(entity => entity.ToScreenId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<AnalysisArtifact>(artifact =>
        {
            artifact.ToTable("DesignAnalysisArtifacts");
            artifact.Property(entity => entity.Id).ValueGeneratedNever();
            artifact.Property(entity => entity.Kind).HasMaxLength(40);
            artifact.Property(entity => entity.SchemaVersion).HasMaxLength(20);
            artifact.Property(entity => entity.StorageKey).HasMaxLength(320);
            artifact.Property(entity => entity.Sha256).HasMaxLength(64).IsUnicode(false).IsFixedLength();
            artifact.HasIndex(entity => entity.StorageKey).IsUnique();
            artifact.HasIndex(entity => entity.ScreenId);
            artifact.HasOne<DesignAnalysisRun>()
                .WithMany()
                .HasForeignKey(entity => entity.RunId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // Cost history has no foreign keys, so it survives deletion of the design it relates to.
        builder.Entity<ModelExecution>(execution =>
        {
            execution.Property(entity => entity.Id).ValueGeneratedNever();
            execution.Property(entity => entity.Provider).HasMaxLength(40);
            execution.Property(entity => entity.Model).HasMaxLength(100);
            execution.Property(entity => entity.PromptVersion).HasMaxLength(60);
            execution.Property(entity => entity.Outcome).HasMaxLength(20);
            execution.Property(entity => entity.EstimatedCostUsd).HasPrecision(12, 6);
            execution.Property(entity => entity.ProviderRequestId).HasMaxLength(200);
            execution.Property(entity => entity.CorrelationId).HasMaxLength(64);
            execution.HasIndex(entity => entity.RunId);
            execution.HasIndex(entity => new { entity.ProjectId, entity.OccurredAtUtc });
        });
    }
}
