using Microsoft.EntityFrameworkCore;
using Vilco.Domain.Blueprints;
using Vilco.Domain.Projects;
using Vilco.Domain.Requirements;

namespace Vilco.Infrastructure.Persistence;

internal static class BlueprintModel
{
    public const string ImmutableTrigger = "TR_BlueprintVersions_Immutable";

    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<RequirementQuestion>(question =>
        {
            question.Property(entity => entity.Id).ValueGeneratedNever();
            question.Property(entity => entity.Key).HasMaxLength(200);
            question.Property(entity => entity.Subject).HasMaxLength(300);
            question.Property(entity => entity.Prompt).HasMaxLength(500);
            question.Property(entity => entity.Reason).HasMaxLength(300);
            question.Property(entity => entity.AnswerValue).HasMaxLength(100);
            question.Property(entity => entity.AnswerText).HasMaxLength(RequirementQuestion.AnswerTextMaxLength);
            question.Property(entity => entity.RowVersion).IsRowVersion();

            // Binary comparison, so that labels differing only by accent stay separate questions.
            question.Property(entity => entity.Key).UseCollation("Latin1_General_100_BIN2");
            question.HasIndex(entity => new { entity.ProjectId, entity.Key }).IsUnique();
            question.HasOne<Project>()
                .WithMany()
                .HasForeignKey(entity => entity.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ProjectRequirement>(requirement =>
        {
            requirement.ToTable("Requirements");
            requirement.Property(entity => entity.Id).ValueGeneratedNever();
            requirement.Property(entity => entity.Title).HasMaxLength(ProjectRequirement.TitleMaxLength);
            requirement.Property(entity => entity.Description).HasMaxLength(ProjectRequirement.DescriptionMaxLength);
            requirement.Property(entity => entity.RowVersion).IsRowVersion();
            requirement.HasIndex(entity => new { entity.ProjectId, entity.Number }).IsUnique();
            requirement.HasIndex(entity => entity.QuestionId).IsUnique().HasFilter("[QuestionId] IS NOT NULL");
            requirement.HasOne<Project>()
                .WithMany()
                .HasForeignKey(entity => entity.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);
            requirement.HasOne<RequirementQuestion>()
                .WithMany()
                .HasForeignKey(entity => entity.QuestionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<RequirementDecision>(decision =>
        {
            decision.Property(entity => entity.Id).ValueGeneratedNever();
            decision.Property(entity => entity.Title).HasMaxLength(ProjectRequirement.TitleMaxLength);
            decision.Property(entity => entity.Description).HasMaxLength(ProjectRequirement.DescriptionMaxLength);
            decision.HasIndex(entity => new { entity.RequirementId, entity.DecidedAtUtc });
            decision.HasOne<ProjectRequirement>()
                .WithMany()
                .HasForeignKey(entity => entity.RequirementId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ProjectBlueprint>(blueprint =>
        {
            blueprint.ToTable("Blueprints");
            blueprint.Property(entity => entity.Id).ValueGeneratedNever();
            blueprint.Property(entity => entity.RowVersion).IsRowVersion();
            blueprint.HasIndex(entity => entity.ProjectId).IsUnique();
            blueprint.HasOne<Project>()
                .WithMany()
                .HasForeignKey(entity => entity.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<BlueprintVersion>(version =>
        {
            version.ToTable("BlueprintVersions", table => table.HasTrigger(ImmutableTrigger));
            version.Property(entity => entity.Id).ValueGeneratedNever();
            version.Property(entity => entity.SchemaVersion).HasMaxLength(20);
            version.Property(entity => entity.StorageKey).HasMaxLength(320);
            version.Property(entity => entity.ContentHash).HasMaxLength(64).IsUnicode(false).IsFixedLength();
            version.Property(entity => entity.RowVersion).IsRowVersion();
            version.HasIndex(entity => new { entity.BlueprintId, entity.VersionNumber }).IsUnique();
            version.HasOne<ProjectBlueprint>()
                .WithMany()
                .HasForeignKey(entity => entity.BlueprintId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
