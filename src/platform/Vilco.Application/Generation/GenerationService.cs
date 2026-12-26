using Microsoft.EntityFrameworkCore;
using Vilco.Application.Blueprints;
using Vilco.Application.Common;
using Vilco.Application.Jobs;
using Vilco.Domain.Blueprints;
using Vilco.Domain.Generation;
using Vilco.Domain.Jobs;
using Vilco.Domain.Organizations;
using Vilco.Domain.Projects;

namespace Vilco.Application.Generation;

public sealed record StartGenerationRequest(Guid BlueprintVersionId);

public sealed record GenerationDto(
    Guid Id,
    Guid ProjectId,
    int BlueprintVersionNumber,
    GenerationStatus Status,
    GenerationStage Stage,
    int FileCount,
    long ArchiveSizeBytes,
    string? ArchiveSha256,
    string? FailureSummary,
    DateTime CreatedAtUtc,
    DateTime? CompletedAtUtc);

public sealed record CaptureDto(Guid Id, string ScreenName, Guid? AssetId, int Width, int Height);

public sealed record GenerationDetailDto(
    GenerationDto Generation,
    QualityReport Report,
    IReadOnlyList<CaptureDto> Captures);

public sealed class GenerationService(
    IVilcoDbContext database,
    AccessControl access,
    ActivityRecorder activity,
    IRequestContext request,
    BlueprintReader blueprints,
    IContentLinkService links,
    IEnumerable<IJobHandler> handlers,
    TimeProvider clock)
{
    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public async Task<GenerationDto> StartAsync(
        Guid projectId,
        StartGenerationRequest input,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Member, cancellationToken);
        var key = Validate.OptionalText(idempotencyKey, "Idempotency-Key", 100);
        if (key.Length == 0)
        {
            key = Guid.NewGuid().ToString("N");
        }

        var existing = await Query(projectId)
            .FirstOrDefaultAsync(row => row.Generation.IdempotencyKey == key, cancellationToken);
        if (existing is not null)
        {
            return ToDto(existing.Generation, existing.VersionNumber);
        }

        var version = await database.BlueprintVersions.AsNoTracking().FirstOrDefaultAsync(
            candidate => candidate.Id == input.BlueprintVersionId && database.Blueprints.Any(
                blueprint => blueprint.Id == candidate.BlueprintId && blueprint.ProjectId == projectId),
            cancellationToken)
            ?? throw new ResourceNotFoundException("Blueprint version");
        if (version.Status != BlueprintStatus.Approved)
        {
            throw new ConflictException("blueprint_not_approved", "Approve this Blueprint version first.");
        }

        var document = await blueprints.ReadAsync(version, cancellationToken);
        if (document.Target.Scope == "backend")
        {
            throw new ConflictException("scope_unsupported", "Vilco cannot generate a backend on its own yet.");
        }

        if (!ProjectStatusTransitions.CanTransition(project.Status, ProjectStatus.Generating))
        {
            throw new ConflictException(
                "project_not_ready",
                project.Status == ProjectStatus.BlueprintReview
                    ? "There is a newer Blueprint draft. Approve it before you generate the application."
                    : "The project cannot be generated in its current state.");
        }

        project.TransitionTo(ProjectStatus.Generating, NowUtc);
        var generation = ProjectGeneration.Start(projectId, version.Id, key, request.UserId, NowUtc);
        database.Generations.Add(generation);
        var job = PlatformJob.Create(
            projectId,
            JobTypes.WriteFiles,
            generation.Id,
            $"{JobTypes.WriteFiles}:{generation.Id:N}",
            request.CorrelationId,
            NowUtc);
        database.Jobs.Add(job);
        activity.Audit(
            "generation.started",
            "generation",
            generation.Id,
            project.OrganizationId,
            projectId,
            new { version.VersionNumber, version.ContentHash });
        activity.Publish("GenerationRequested", projectId, job.Id, new { generationId = generation.Id, versionId = version.Id });
        await database.SaveChangesAsync(cancellationToken);
        return ToDto(generation, version.VersionNumber);
    }

    public async Task<Page<GenerationDto>> ListAsync(
        Guid projectId,
        int pageNumber,
        int pageSize,
        CancellationToken cancellationToken)
    {
        await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        var page = await Query(projectId)
            .OrderByDescending(row => row.Generation.CreatedAtUtc)
            .ThenBy(row => row.Generation.Id)
            .ToPageAsync(pageNumber, pageSize, cancellationToken);
        return new Page<GenerationDto>(
            [.. page.Items.Select(row => ToDto(row.Generation, row.VersionNumber))],
            page.PageNumber,
            page.PageSize,
            page.TotalCount);
    }

    public async Task<GenerationDetailDto> GetAsync(Guid generationId, CancellationToken cancellationToken)
    {
        var (generation, _) = await FindAsync(generationId, OrganizationRole.Viewer, cancellationToken);
        var version = await database.BlueprintVersions.AsNoTracking()
            .FirstAsync(candidate => candidate.Id == generation.BlueprintVersionId, cancellationToken);
        var checks = await database.GenerationChecks.AsNoTracking()
            .Where(check => check.GenerationId == generationId)
            .ToListAsync(cancellationToken);
        var captures = await database.GenerationCaptures.AsNoTracking()
            .Where(capture => capture.GenerationId == generationId)
            .OrderBy(capture => capture.Position)
            .Select(capture => new CaptureDto(
                capture.Id,
                capture.ScreenName,
                capture.AssetId,
                capture.Width,
                capture.Height))
            .ToListAsync(cancellationToken);
        var document = await blueprints.ReadAsync(version, cancellationToken);
        return new GenerationDetailDto(
            ToDto(generation, version.VersionNumber),
            QualityReports.Create(
                generation,
                document,
                version.ContentHash,
                checks,
                generation.CompletedAtUtc ?? NowUtc),
            captures);
    }

    public async Task CancelAsync(Guid generationId, CancellationToken cancellationToken)
    {
        var (generation, project) = await FindAsync(generationId, OrganizationRole.Member, cancellationToken);
        if (generation.Status != GenerationStatus.Running)
        {
            throw new ConflictException("generation_finished", "This generation has already finished.");
        }

        var jobs = await database.Jobs
            .Where(job => job.ProjectId == project.Id && job.SubjectId == generationId)
            .ToListAsync(cancellationToken);
        foreach (var job in jobs.Where(job => !job.IsTerminal))
        {
            job.RequestCancellation(NowUtc);
            if (job.IsTerminal)
            {
                await handlers.Single(handler => handler.JobType == job.Type).OnAbandonedAsync(job, cancellationToken);
            }
        }

        activity.Audit("generation.cancelled", "generation", generationId, project.OrganizationId, project.Id);
        await database.SaveChangesAsync(cancellationToken);
    }

    public async Task<ContentLink> CreateArchiveLinkAsync(Guid generationId, CancellationToken cancellationToken)
    {
        var (generation, project) = await FindAsync(generationId, OrganizationRole.Viewer, cancellationToken);
        if (generation.ArchiveKey is null)
        {
            throw new ConflictException("archive_missing", "This generation has no download.");
        }

        activity.Audit("generation.downloaded", "generation", generationId, project.OrganizationId, project.Id);
        await database.SaveChangesAsync(cancellationToken);
        return links.Create(ContentKind.Archive, generationId);
    }

    public async Task<ContentLink> CreateCaptureLinkAsync(
        Guid generationId,
        Guid captureId,
        CancellationToken cancellationToken)
    {
        await FindAsync(generationId, OrganizationRole.Viewer, cancellationToken);
        var exists = await database.GenerationCaptures.AnyAsync(
            capture => capture.Id == captureId && capture.GenerationId == generationId,
            cancellationToken);
        return exists
            ? links.Create(ContentKind.Capture, captureId)
            : throw new ResourceNotFoundException("Picture");
    }

    private static GenerationDto ToDto(ProjectGeneration generation, int versionNumber) => new(
        generation.Id,
        generation.ProjectId,
        versionNumber,
        generation.Status,
        generation.Stage,
        generation.FileCount,
        generation.ArchiveSizeBytes,
        generation.ArchiveSha256,
        generation.FailureSummary,
        generation.CreatedAtUtc,
        generation.CompletedAtUtc);

    private IQueryable<GenerationRow> Query(Guid projectId) => database.Generations.AsNoTracking()
        .Where(generation => generation.ProjectId == projectId)
        .Join(
            database.BlueprintVersions,
            generation => generation.BlueprintVersionId,
            version => version.Id,
            (generation, version) => new GenerationRow { Generation = generation, VersionNumber = version.VersionNumber });

    private async Task<(ProjectGeneration Generation, Project Project)> FindAsync(
        Guid generationId,
        OrganizationRole minimumRole,
        CancellationToken cancellationToken)
    {
        var generation = await database.Generations.FirstOrDefaultAsync(
            candidate => candidate.Id == generationId,
            cancellationToken)
            ?? throw new ResourceNotFoundException("Generation");
        try
        {
            return (generation, await access.RequireProjectAsync(generation.ProjectId, minimumRole, cancellationToken));
        }
        catch (ResourceNotFoundException)
        {
            // Same answer as an unknown ID.
            throw new ResourceNotFoundException("Generation");
        }
    }

    private sealed class GenerationRow
    {
        public required ProjectGeneration Generation { get; init; }

        public required int VersionNumber { get; init; }
    }
}
