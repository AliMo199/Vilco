using Microsoft.EntityFrameworkCore;
using Vilco.Domain.Codebases;
using Vilco.Domain.Organizations;
using Vilco.Domain.Projects;

namespace Vilco.Infrastructure.Persistence;

internal static class CodeModel
{
    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<CodeVersion>(version =>
        {
            version.Property(entity => entity.Id).ValueGeneratedNever();
            version.Property(entity => entity.FileName).HasMaxLength(CodeVersion.FileNameMaxLength);
            version.Property(entity => entity.ArchiveKey).HasMaxLength(320);
            version.Property(entity => entity.ArchiveSha256).HasMaxLength(64).IsUnicode(false).IsFixedLength();
            version.Property(entity => entity.FailureSummary).HasMaxLength(500);
            version.Property(entity => entity.RowVersion).IsRowVersion();
            version.HasIndex(entity => new { entity.ProjectId, entity.Number }).IsUnique();
            version.HasOne<Project>()
                .WithMany()
                .HasForeignKey(entity => entity.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<CodeChange>(change =>
        {
            change.Property(entity => entity.Id).ValueGeneratedNever();
            change.Property(entity => entity.Request).HasMaxLength(CodeChange.RequestMaxLength);
            change.Property(entity => entity.IdempotencyKey).HasMaxLength(100);
            change.Property(entity => entity.Model).HasMaxLength(AiConnection.ModelMaxLength);
            change.Property(entity => entity.Summary).HasMaxLength(4000);
            change.Property(entity => entity.ResultKey).HasMaxLength(320);
            change.Property(entity => entity.PatchKey).HasMaxLength(320);
            change.Property(entity => entity.FailureSummary).HasMaxLength(2000);
            change.Property(entity => entity.RowVersion).IsRowVersion();
            change.HasIndex(entity => new { entity.ProjectId, entity.IdempotencyKey }).IsUnique();
            change.HasIndex(entity => new { entity.ProjectId, entity.CreatedAtUtc });
            change.HasOne<Project>()
                .WithMany()
                .HasForeignKey(entity => entity.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);
            change.HasOne<CodeVersion>()
                .WithMany()
                .HasForeignKey(entity => entity.BaseVersionId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
