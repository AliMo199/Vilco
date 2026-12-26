using Microsoft.EntityFrameworkCore;
using Vilco.Domain.Analysis;
using Vilco.Domain.Blueprints;
using Vilco.Domain.Generation;
using Vilco.Domain.Projects;

namespace Vilco.Infrastructure.Persistence;

internal static class GenerationModel
{
    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<ProjectGeneration>(generation =>
        {
            generation.ToTable("GenerationJobs");
            generation.Property(entity => entity.Id).ValueGeneratedNever();
            generation.Property(entity => entity.IdempotencyKey).HasMaxLength(100);
            generation.Property(entity => entity.AdapterId).HasMaxLength(60);
            generation.Property(entity => entity.AdapterVersion).HasMaxLength(20);
            generation.Property(entity => entity.SourceKey).HasMaxLength(320);
            generation.Property(entity => entity.ArchiveKey).HasMaxLength(320);
            generation.Property(entity => entity.ArchiveSha256).HasMaxLength(64).IsUnicode(false).IsFixedLength();
            generation.Property(entity => entity.FailureSummary).HasMaxLength(ProjectGeneration.FailureSummaryMaxLength);
            generation.Property(entity => entity.RowVersion).IsRowVersion();
            generation.HasIndex(entity => new { entity.ProjectId, entity.IdempotencyKey }).IsUnique();
            generation.HasIndex(entity => new { entity.ProjectId, entity.CreatedAtUtc });
            generation.HasOne<Project>()
                .WithMany()
                .HasForeignKey(entity => entity.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);
            generation.HasOne<ProjectGeneration>()
                .WithMany()
                .HasForeignKey(entity => entity.RepairOfId)
                .OnDelete(DeleteBehavior.Restrict);
            generation.HasOne<BlueprintVersion>()
                .WithMany()
                .HasForeignKey(entity => entity.BlueprintVersionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<GenerationCheck>(check =>
        {
            check.Property(entity => entity.Id).ValueGeneratedNever();
            check.Property(entity => entity.Name).HasMaxLength(40);
            check.HasIndex(entity => new { entity.GenerationId, entity.Name }).IsUnique();
            check.HasOne<ProjectGeneration>()
                .WithMany()
                .HasForeignKey(entity => entity.GenerationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // AssetId has no foreign key, because the design file can be deleted later.
        builder.Entity<GenerationCapture>(capture =>
        {
            capture.Property(entity => entity.Id).ValueGeneratedNever();
            capture.Property(entity => entity.ScreenName).HasMaxLength(DesignScreen.NameMaxLength);
            capture.Property(entity => entity.StorageKey).HasMaxLength(320);
            capture.Property(entity => entity.DifferenceKey).HasMaxLength(320);
            capture.HasIndex(entity => new { entity.GenerationId, entity.Position }).IsUnique();
            capture.HasIndex(entity => entity.AssetId);
            capture.HasOne<ProjectGeneration>()
                .WithMany()
                .HasForeignKey(entity => entity.GenerationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<QualityIssue>(issue =>
        {
            issue.Property(entity => entity.Id).ValueGeneratedNever();
            issue.Property(entity => entity.Kind).HasMaxLength(20);
            issue.Property(entity => entity.ElementName).HasMaxLength(DesignElement.NameMaxLength);
            issue.Property(entity => entity.Message).HasMaxLength(200);
            issue.HasIndex(entity => new { entity.CaptureId, entity.Position }).IsUnique();
            issue.HasOne<GenerationCapture>()
                .WithMany()
                .HasForeignKey(entity => entity.CaptureId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
