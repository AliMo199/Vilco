using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Analysis;
using Vilco.Application.Common;
using Vilco.Application.DesignAssets;
using Vilco.Application.Generation;
using Vilco.Application.Jobs;
using Vilco.Application.Usage;
using Vilco.Domain.Codebases;
using Vilco.Domain.Jobs;
using Vilco.Domain.Organizations;
using Vilco.Domain.Projects;

namespace Vilco.Application.Codebases;

public sealed record CodeVersionDto(
    Guid Id,
    int Number,
    string FileName,
    long SizeBytes,
    CodeVersionStatus Status,
    string? FailureSummary,
    CodeOverview? Overview,
    CodeCheckResult? Checks,
    Guid? ChangeId,
    DateTime CreatedAtUtc);

public sealed record CodeChangeDto(
    Guid Id,
    Guid ProjectId,
    int BaseVersionNumber,
    string Request,
    CodeChangeStatus Status,
    CodeChangeStage Stage,
    int Attempt,
    string Model,
    string? Summary,
    bool? MadeChecksWorse,
    string? FailureSummary,
    DateTime CreatedAtUtc);

public sealed record CodebaseDto(
    CodeVersionDto? Current,
    IReadOnlyList<CodeVersionDto> Versions,
    IReadOnlyList<CodeChangeDto> Changes,
    AiTargetDto? Ai);

public sealed record DiffLineDto(DiffKind Kind, string Text);

public sealed record DiffHunkDto(int OldStart, int NewStart, IReadOnlyList<DiffLineDto> Lines);

public sealed record DiffFileDto(string Path, string Kind, int Added, int Removed, bool IsTest, IReadOnlyList<DiffHunkDto> Hunks);

public sealed record CodeChangeDetailDto(
    CodeChangeDto Change,
    IReadOnlyList<DiffFileDto> Files,
    CodeCheckResult? Before,
    CodeCheckResult? After,
    string? NoChecksReason,
    IReadOnlyList<string> Suppressions,
    decimal EstimatedCostUsd,
    bool CanAccept);

public sealed record StartCodeChangeRequest(string? Request, bool MayChangeTests);

public sealed class CodebaseService(
    IVilcoDbContext database,
    AccessControl access,
    ActivityRecorder activity,
    IRequestContext request,
    IObjectStorage storage,
    IContentLinkService links,
    CodeWorkspace workspace,
    UsageService usage,
    IEnumerable<IJobHandler> handlers)
{
    private const int MaxDiffLines = 3000;

    /// <summary>Checks access and state before the request body is read.</summary>
    public async Task<Project> AuthorizeUploadAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Member, cancellationToken);
        project.EnsureCodeChangeAllowed();
        return project;
    }

    public async Task<CodeVersionDto> UploadAsync(
        Project project,
        string? fileName,
        byte[] content,
        CancellationToken cancellationToken)
    {
        if (content.LongLength > workspace.Limits.MaxArchiveBytes)
        {
            throw new UploadRejectedException(
                "file_too_large",
                $"Archives can be at most {workspace.Limits.MaxArchiveBytes / (1024 * 1024)} MB. Leave out node_modules and built files.",
                tooLarge: true);
        }

        if (!content.AsSpan().StartsWith("PK"u8))
        {
            throw new UploadRejectedException("unsupported_content", "The file is not a ZIP archive.");
        }

        await usage.EnsureStorageAsync(project.OrganizationId, content.Length, cancellationToken);
        var number = 1 + (await database.CodeVersions
            .Where(version => version.ProjectId == project.Id)
            .MaxAsync(version => (int?)version.Number, cancellationToken) ?? 0);
        var id = Guid.CreateVersion7();
        var key = CodeWorkspace.Key(project, "code", id, "archive.zip");
        await storage.PutAsync(key, new MemoryStream(content), "application/zip", cancellationToken);
        try
        {
            var version = CodeVersion.Upload(
                id,
                project.Id,
                number,
                FileNames.Sanitize(fileName, ".zip"),
                key,
                ProjectArchive.Hash(content),
                content.Length,
                request.UserId,
                workspace.NowUtc);
            if (project.Status == ProjectStatus.Draft)
            {
                project.TransitionTo(ProjectStatus.Uploading, workspace.NowUtc);
            }

            project.TransitionTo(ProjectStatus.Processing, workspace.NowUtc);
            database.CodeVersions.Add(version);
            database.Jobs.Add(PlatformJob.Create(
                project.Id,
                JobTypes.ImportCode,
                version.Id,
                $"{JobTypes.ImportCode}:{version.Id:N}",
                request.CorrelationId,
                workspace.NowUtc));
            activity.Audit("code.uploaded", "code_version", version.Id, project.OrganizationId, project.Id, new { number, content.Length });
            await database.SaveChangesAsync(cancellationToken);
            return ToDto(version);
        }
        catch
        {
            // The object is unreferenced, so remove it even when the request was cancelled.
            await storage.DeleteAsync(key, CancellationToken.None);
            throw;
        }
    }

    public async Task<CodebaseDto> GetAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        var versions = await database.CodeVersions.AsNoTracking()
            .Where(version => version.ProjectId == projectId)
            .OrderByDescending(version => version.Number)
            .Take(20)
            .ToListAsync(cancellationToken);
        var changes = await Query()
            .Where(row => row.Change.ProjectId == projectId)
            .OrderByDescending(row => row.Change.CreatedAtUtc)
            .Take(20)
            .ToListAsync(cancellationToken);
        var connection = await database.AiConnections.AsNoTracking().FirstOrDefaultAsync(
            candidate => candidate.OrganizationId == project.OrganizationId,
            cancellationToken);
        var current = versions.Find(version => version.Status == CodeVersionStatus.Ready);
        return new CodebaseDto(
            current is null ? null : ToDto(current),
            [.. versions.Select(version => ToDto(version) with { Checks = null, Overview = null })],
            [.. changes.Select(ToDto)],
            connection is null
                ? null
                : new AiTargetDto(
                    connection.Kind,
                    connection.Model,
                    Ai.AiConnectionService.DescribeHost(connection.Kind, connection.BaseUrl)));
    }

    public async Task<CodeChangeDto> StartChangeAsync(
        Guid projectId,
        StartCodeChangeRequest input,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Member, cancellationToken);
        var text = Validate.RequiredText(input.Request, "request", CodeChange.RequestMaxLength);
        var key = Validate.OptionalText(idempotencyKey, "Idempotency-Key", 100);
        if (key.Length == 0)
        {
            key = Guid.NewGuid().ToString("N");
        }

        var existing = await Query()
            .FirstOrDefaultAsync(row => row.Change.ProjectId == projectId && row.Change.IdempotencyKey == key, cancellationToken);
        if (existing is not null)
        {
            return ToDto(existing);
        }

        project.EnsureCodeChangeAllowed();
        var version = await FindCurrentAsync(projectId, cancellationToken)
            ?? throw new ConflictException("no_code", "Upload your code first.");
        var connection = await database.AiConnections.AsNoTracking().FirstOrDefaultAsync(
            candidate => candidate.OrganizationId == project.OrganizationId,
            cancellationToken)
            ?? throw new ConflictException("ai_not_connected", "An organization admin must connect an AI model first.");
        project.TransitionTo(ProjectStatus.Processing, workspace.NowUtc);
        var change = CodeChange.Start(version, text, input.MayChangeTests, key, connection, request.UserId, workspace.NowUtc);
        database.CodeChanges.Add(change);
        await usage.ReserveCodeChangeAsync(project.OrganizationId, change, cancellationToken);
        database.Jobs.Add(CodeChangeStageHandler.CreateJob(JobTypes.WriteCode, change, request.CorrelationId, workspace.NowUtc));
        activity.Audit("code.change_requested", "code_change", change.Id, project.OrganizationId, projectId, new { change.MayChangeTests });
        await database.SaveChangesAsync(cancellationToken);
        return ToDto(new ChangeRow { Change = change, VersionNumber = version.Number });
    }

    public async Task<CodeChangeDetailDto> GetChangeAsync(Guid changeId, CancellationToken cancellationToken)
    {
        var (change, project) = await FindChangeAsync(changeId, OrganizationRole.Viewer, cancellationToken);
        var version = await database.CodeVersions.AsNoTracking()
            .FirstAsync(candidate => candidate.Id == change.BaseVersionId, cancellationToken);
        IReadOnlyList<DiffFileDto> files = [];
        IReadOnlyList<string> suppressions = [];
        if (change.ResultKey is not null && change.Status != CodeChangeStatus.Running)
        {
            var archive = await workspace.ReadArchiveAsync(version, cancellationToken);
            var edits = await workspace.ReadEditsAsync(change, cancellationToken);
            var original = archive.ReadTexts([]);
            files = [.. edits.Select(edit => CreateDiff(edit.Path, original.GetValueOrDefault(edit.Path), edit.Text))];
            suppressions = CodeRules.FindSuppressions(files.SelectMany(file => file.Hunks)
                .SelectMany(hunk => hunk.Lines)
                .Where(line => line.Kind == DiffKind.Added)
                .Select(line => line.Text));
        }

        var overview = Read<CodeOverview>(version.OverviewJson);
        var current = await FindCurrentAsync(project.Id, cancellationToken);
        return new CodeChangeDetailDto(
            ToDto(new ChangeRow { Change = change, VersionNumber = version.Number }),
            files,
            Read<CodeCheckResult>(version.ChecksJson),
            Read<CodeCheckResult>(change.ChecksJson),
            overview?.NoChecksReason,
            suppressions,
            await database.ModelExecutions
                .Where(execution => execution.RunId == changeId)
                .SumAsync(execution => execution.EstimatedCostUsd, cancellationToken),
            change.Status == CodeChangeStatus.Proposed && current?.Id == version.Id);
    }

    /// <summary>Makes the change part of the code. The version before it stays available.</summary>
    public async Task<CodeVersionDto> AcceptAsync(Guid changeId, CancellationToken cancellationToken)
    {
        var (change, project) = await FindChangeAsync(changeId, OrganizationRole.Member, cancellationToken);
        project.EnsureCodeChangeAllowed();
        change.Accept();
        var previous = await FindCurrentAsync(project.Id, cancellationToken);
        if (previous?.Id != change.BaseVersionId)
        {
            throw new ConflictException("code_moved_on", "The code changed since this proposal. Ask for the change again.");
        }

        var archive = await workspace.ReadArchiveAsync(previous, cancellationToken);
        var content = archive.Write(await workspace.ReadEditsAsync(change, cancellationToken));
        await usage.EnsureStorageAsync(project.OrganizationId, content.Length, cancellationToken);

        // Reading it again proves that the new archive is complete.
        var overview = CodeOverview.Create(CodeArchive.Read(content, workspace.Limits));
        var id = Guid.CreateVersion7();
        var key = await workspace.SaveAsync(
            CodeWorkspace.Key(project, "code", id, "archive.zip"),
            content,
            "application/zip",
            cancellationToken);
        var version = CodeVersion.FromChange(
            id,
            previous,
            change,
            key,
            ProjectArchive.Hash(content),
            content.Length,
            JsonSerializer.Serialize(overview, AnalysisJson.Options),
            request.UserId,
            workspace.NowUtc);
        database.CodeVersions.Add(version);
        activity.Audit("code.change_accepted", "code_change", changeId, project.OrganizationId, project.Id, new { version.Number });
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await storage.DeleteAsync(key, CancellationToken.None);
            throw;
        }

        return ToDto(version);
    }

    public async Task DiscardAsync(Guid changeId, CancellationToken cancellationToken)
    {
        var (change, project) = await FindChangeAsync(changeId, OrganizationRole.Member, cancellationToken);
        change.Discard();
        activity.Audit("code.change_discarded", "code_change", changeId, project.OrganizationId, project.Id);
        await database.SaveChangesAsync(cancellationToken);
    }

    public async Task CancelAsync(Guid changeId, CancellationToken cancellationToken)
    {
        var (change, project) = await FindChangeAsync(changeId, OrganizationRole.Member, cancellationToken);
        if (change.Status != CodeChangeStatus.Running)
        {
            throw new ConflictException("change_finished", "This change has already finished.");
        }

        var jobs = await database.Jobs
            .Where(job => job.ProjectId == project.Id && job.SubjectId == changeId)
            .ToListAsync(cancellationToken);
        foreach (var job in jobs.Where(job => !job.IsTerminal))
        {
            job.RequestCancellation(workspace.NowUtc);
            if (job.IsTerminal)
            {
                await handlers.Single(handler => handler.JobType == job.Type).OnAbandonedAsync(job, cancellationToken);
            }
        }

        activity.Audit("code.change_cancelled", "code_change", changeId, project.OrganizationId, project.Id);
        await database.SaveChangesAsync(cancellationToken);
    }

    public async Task<ContentLink> CreateArchiveLinkAsync(Guid projectId, Guid versionId, CancellationToken cancellationToken)
    {
        await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        return await database.CodeVersions.AnyAsync(
            version => version.Id == versionId && version.ProjectId == projectId,
            cancellationToken)
            ? links.Create(ContentKind.Code, versionId)
            : throw new ResourceNotFoundException("Version");
    }

    public async Task<ContentLink> CreatePatchLinkAsync(Guid changeId, CancellationToken cancellationToken)
    {
        var (change, _) = await FindChangeAsync(changeId, OrganizationRole.Viewer, cancellationToken);
        return change.PatchKey is null
            ? throw new ConflictException("patch_missing", "This change has no patch.")
            : links.Create(ContentKind.Patch, changeId);
    }

    private static DiffFileDto CreateDiff(string path, string? before, string? after)
    {
        var lines = LineDiff.Compare(before ?? string.Empty, after ?? string.Empty);
        var left = MaxDiffLines;
        List<DiffHunkDto> hunks = [];
        foreach (var hunk in LineDiff.Group(lines).TakeWhile(_ => left > 0))
        {
            hunks.Add(new DiffHunkDto(
                hunk.OldStart,
                hunk.NewStart,
                [.. hunk.Lines.Take(left).Select(line => new DiffLineDto(line.Kind, line.Text.TrimEnd('\r', '\n')))]));
            left -= hunk.Lines.Count;
        }

        return new DiffFileDto(
            path,
            before is null ? "added" : after is null ? "deleted" : "modified",
            lines.Count(line => line.Kind == DiffKind.Added),
            lines.Count(line => line.Kind == DiffKind.Removed),
            CodeRules.IsTest(path),
            hunks);
    }

    private static T? Read<T>(string? json)
        where T : class => json is null ? null : JsonSerializer.Deserialize<T>(json, AnalysisJson.Options);

    private static CodeVersionDto ToDto(CodeVersion version) => new(
        version.Id,
        version.Number,
        version.FileName,
        version.ArchiveSizeBytes,
        version.Status,
        version.FailureSummary,
        Read<CodeOverview>(version.OverviewJson),
        Read<CodeCheckResult>(version.ChecksJson),
        version.ChangeId,
        version.CreatedAtUtc);

    private static CodeChangeDto ToDto(ChangeRow row) => new(
        row.Change.Id,
        row.Change.ProjectId,
        row.VersionNumber,
        row.Change.Request,
        row.Change.Status,
        row.Change.Stage,
        row.Change.Attempt,
        row.Change.Model,
        row.Change.Summary,
        row.Change.MadeChecksWorse,
        row.Change.FailureSummary,
        row.Change.CreatedAtUtc);

    private Task<CodeVersion?> FindCurrentAsync(Guid projectId, CancellationToken cancellationToken) =>
        database.CodeVersions.AsNoTracking()
            .Where(version => version.ProjectId == projectId && version.Status == CodeVersionStatus.Ready)
            .OrderByDescending(version => version.Number)
            .FirstOrDefaultAsync(cancellationToken);

    private IQueryable<ChangeRow> Query() => database.CodeChanges.AsNoTracking().Join(
        database.CodeVersions,
        change => change.BaseVersionId,
        version => version.Id,
        (change, version) => new ChangeRow { Change = change, VersionNumber = version.Number });

    private async Task<(CodeChange Change, Project Project)> FindChangeAsync(
        Guid changeId,
        OrganizationRole minimumRole,
        CancellationToken cancellationToken)
    {
        var change = await database.CodeChanges.FirstOrDefaultAsync(candidate => candidate.Id == changeId, cancellationToken)
            ?? throw new ResourceNotFoundException("Change");
        try
        {
            return (change, await access.RequireProjectAsync(change.ProjectId, minimumRole, cancellationToken));
        }
        catch (ResourceNotFoundException)
        {
            // Same answer as an unknown ID.
            throw new ResourceNotFoundException("Change");
        }
    }

    private sealed class ChangeRow
    {
        public required CodeChange Change { get; init; }

        public required int VersionNumber { get; init; }
    }
}
