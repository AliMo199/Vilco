using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Common;
using Vilco.Application.Requirements;
using Vilco.Domain.Analysis;
using Vilco.Domain.Blueprints;
using Vilco.Domain.Organizations;
using Vilco.Domain.Projects;

namespace Vilco.Application.Blueprints;

public sealed record BlueprintVersionDto(
    Guid Id,
    int VersionNumber,
    BlueprintStatus Status,
    string ContentHash,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    string? ApprovedByName,
    DateTime? ApprovedAtUtc,
    string RowVersion);

public sealed record BlueprintDetailDto(
    BlueprintVersionDto Version,
    bool IsOutdated,
    BlueprintDocument Document,
    IReadOnlyList<BlueprintIssue> Issues);

public sealed record SaveBlueprintRequest(BlueprintEdit? Edit, string? RowVersion);

/// <summary>ContentHash proves which content the user looked at.</summary>
public sealed record ApproveBlueprintRequest(string? ContentHash);

/// <summary>Reads stored Blueprints and refuses content that no longer matches its hash.</summary>
public sealed class BlueprintReader(IObjectStorage storage)
{
    public async Task<BlueprintDocument> ReadAsync(BlueprintVersion version, CancellationToken cancellationToken)
    {
        await using var stored = await storage.OpenReadAsync(version.StorageKey, cancellationToken)
            ?? throw new InvalidOperationException($"The content of Blueprint version {version.Id} is missing.");
        var content = new MemoryStream();
        await stored.CopyToAsync(content, cancellationToken);
        var hash = Convert.ToHexStringLower(SHA256.HashData(content.ToArray()));
        return hash == version.ContentHash
            ? JsonSerializer.Deserialize<BlueprintDocument>(content.ToArray(), BlueprintJson.Options)!
            : throw new InvalidOperationException($"The content of Blueprint version {version.Id} was altered.");
    }
}

public sealed class BlueprintService(
    IVilcoDbContext database,
    AccessControl access,
    ActivityRecorder activity,
    IRequestContext request,
    IObjectStorage storage,
    BlueprintReader reader,
    ReviewedDesignReader designs,
    RequirementService requirements,
    IUserDirectory users,
    TimeProvider clock)
{
    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public async Task<IReadOnlyList<BlueprintVersionDto>> ListAsync(Guid projectId, CancellationToken cancellationToken)
    {
        await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        var versions = await Versions(projectId).AsNoTracking()
            .OrderByDescending(version => version.VersionNumber)
            .Take(Paging.MaxPageSize)
            .ToListAsync(cancellationToken);
        return await ToDtosAsync(versions, cancellationToken);
    }

    public async Task<BlueprintDetailDto> GetAsync(Guid projectId, Guid versionId, CancellationToken cancellationToken)
    {
        await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        var version = await FindAsync(projectId, versionId, cancellationToken);
        return await ToDetailAsync(projectId, version, await ReadAsync(version, cancellationToken), cancellationToken);
    }

    /// <summary>Builds a new draft from the current review and answers. It replaces an existing draft.</summary>
    public async Task<BlueprintDetailDto> BuildAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await RequireEditableAsync(projectId, cancellationToken);
        var (runId, design) = await designs.ReadAsync(projectId, cancellationToken);
        var questions = await requirements.SyncQuestionsAsync(projectId, design, cancellationToken);
        var assetIds = design.Screens.Select(row => row.Screen.AssetId).ToHashSet();
        var assets = await database.DesignAssets.AsNoTracking()
            .Where(asset => assetIds.Contains(asset.Id))
            .OrderBy(asset => asset.CreatedAtUtc)
            .ToListAsync(cancellationToken);
        var tokens = await database.DesignTokens.AsNoTracking()
            .Where(token => token.RunId == runId)
            .OrderBy(token => token.Name)
            .ToListAsync(cancellationToken);
        var known = await database.Requirements
            .Where(requirement => requirement.ProjectId == projectId)
            .OrderBy(requirement => requirement.Number)
            .ToListAsync(cancellationToken);
        return await CreateDraftAsync(
            project,
            runId,
            (blueprintId, number) => BlueprintAssembler.Assemble(
                new AssemblyInput(project, blueprintId, number, design, assets, tokens, questions, known)),
            "blueprint.built",
            cancellationToken);
    }

    /// <summary>Copies an earlier version into a new draft. The earlier version stays as it is.</summary>
    public async Task<BlueprintDetailDto> ReviseAsync(Guid projectId, Guid versionId, CancellationToken cancellationToken)
    {
        var project = await RequireEditableAsync(projectId, cancellationToken);
        var source = await FindAsync(projectId, versionId, cancellationToken);
        var document = await ReadAsync(source, cancellationToken);
        return await CreateDraftAsync(
            project,
            source.RunId,
            (_, number) => document with { Version = number },
            "blueprint.revised",
            cancellationToken);
    }

    public async Task<BlueprintDetailDto> SaveAsync(
        Guid projectId,
        Guid versionId,
        SaveBlueprintRequest input,
        CancellationToken cancellationToken)
    {
        var project = await RequireEditableAsync(projectId, cancellationToken);
        var version = await FindAsync(projectId, versionId, cancellationToken);
        if (!string.Equals(input.RowVersion, Convert.ToBase64String(version.RowVersion), StringComparison.Ordinal))
        {
            throw new ConflictException("stale_version", "Someone else changed this Blueprint. Reload and try again.");
        }

        var document = Apply(
            await ReadAsync(version, cancellationToken),
            input.Edit ?? throw new RequestInvalidException("edit", "This field is required."));
        var previousKey = version.StorageKey;
        await WriteAsync(project, version, document, cancellationToken);
        await SaveOrRemoveAsync(version, previousKey, cancellationToken);
        if (previousKey != version.StorageKey)
        {
            await storage.DeleteAsync(previousKey, CancellationToken.None);
        }

        return await ToDetailAsync(projectId, version, document, cancellationToken);
    }

    public async Task<BlueprintDetailDto> ApproveAsync(
        Guid projectId,
        Guid versionId,
        ApproveBlueprintRequest input,
        CancellationToken cancellationToken)
    {
        var project = await RequireEditableAsync(projectId, cancellationToken);
        var version = await FindAsync(projectId, versionId, cancellationToken);
        if (!string.Equals(input.ContentHash, version.ContentHash, StringComparison.Ordinal))
        {
            throw new ConflictException("stale_version", "This Blueprint changed after you opened it. Review it again.");
        }

        var document = await ReadAsync(version, cancellationToken);
        var errors = BlueprintRules.FindIssues(document).Count(issue => issue.Severity == IssueSeverity.Error);
        if (errors > 0)
        {
            throw new ConflictException("blueprint_invalid", $"Fix {errors} problems before approving this Blueprint.");
        }

        version.Approve(request.UserId, NowUtc);
        project.TransitionTo(ProjectStatus.BlueprintApproved, NowUtc);
        activity.Audit(
            "blueprint.approved",
            "blueprint_version",
            version.Id,
            project.OrganizationId,
            projectId,
            new { version.VersionNumber, version.ContentHash });
        activity.Publish(
            "BlueprintApproved",
            projectId,
            null,
            new { versionId = version.Id, version.VersionNumber, version.ContentHash });
        await database.SaveChangesAsync(cancellationToken);
        return await ToDetailAsync(projectId, version, document, cancellationToken);
    }

    public async Task<IReadOnlyList<BlueprintChange>> CompareAsync(
        Guid projectId,
        Guid versionId,
        Guid againstId,
        CancellationToken cancellationToken)
    {
        await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        var after = await FindAsync(projectId, versionId, cancellationToken);
        var before = await FindAsync(projectId, againstId, cancellationToken);
        return BlueprintDiff.Compare(
            await ReadAsync(before, cancellationToken),
            await ReadAsync(after, cancellationToken));
    }

    private static BlueprintDocument Apply(BlueprintDocument document, BlueprintEdit edit)
    {
        var paths = edit.Routes
            .GroupBy(route => route.ScreenId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Path, StringComparer.Ordinal);
        var edited = document with
        {
            Application = edit.Application,
            Target = BlueprintAssembler.CreateTarget(edit.Scope),
            Routes = edit.Routes,
            Screens = [.. document.Screens.Select(screen => screen with { Route = paths.GetValueOrDefault(screen.Id) })],
            Components = [.. document.Components.Select(component => component with
            {
                Binding = Rebind(component.Binding, document.DataModel, edit.DataModel),
            })],
            DataModel = edit.DataModel,
            Api = edit.Api,
        };
        string[] sections =
        [
            .. BlueprintDiff.Compare(document, edited).Select(change => change.Section).Distinct(StringComparer.Ordinal),
        ];
        var recorded = document.Provenance.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        return edited with
        {
            Provenance =
            [
                .. document.Provenance,
                .. sections
                    .Select(section => new BlueprintProvenance($"edit:{section}", "section", section, "manual_edit", null, null))
                    .Where(entry => !recorded.Contains(entry.Id)),
            ],
        };
    }

    /// <summary>Follows a renamed field by its label. Fields that were removed lose their connection.</summary>
    private static BlueprintBinding? Rebind(BlueprintBinding? binding, BlueprintDataModel before, BlueprintDataModel after)
    {
        if (binding?.EntityId == BlueprintBinding.Identity)
        {
            return binding;
        }

        var entity = after.Entities.FirstOrDefault(candidate => candidate.Id == binding?.EntityId);
        if (binding?.Field is null || entity is null || entity.Fields.Any(field => field.Name == binding.Field))
        {
            return entity is null ? null : binding;
        }

        var label = before.Entities.FirstOrDefault(candidate => candidate.Id == entity.Id)?
            .Fields.FirstOrDefault(field => field.Name == binding.Field)?.Label;
        var renamed = entity.Fields.FirstOrDefault(field => field.Label == label);
        return renamed is null ? null : binding with { Field = renamed.Name };
    }

    private async Task<BlueprintDetailDto> CreateDraftAsync(
        Project project,
        Guid runId,
        Func<Guid, int, BlueprintDocument> createDocument,
        string auditAction,
        CancellationToken cancellationToken)
    {
        var blueprint = await database.Blueprints.FirstOrDefaultAsync(
            candidate => candidate.ProjectId == project.Id,
            cancellationToken);
        if (blueprint is null)
        {
            blueprint = ProjectBlueprint.Create(project.Id);
            database.Blueprints.Add(blueprint);
        }

        var drafts = await database.BlueprintVersions
            .Where(version => version.BlueprintId == blueprint.Id && version.Status == BlueprintStatus.Draft)
            .ToListAsync(cancellationToken);
        drafts.ForEach(draft => draft.Discard(NowUtc));

        var number = blueprint.TakeNextVersionNumber();
        var created = BlueprintVersion.CreateDraft(
            Guid.CreateVersion7(),
            blueprint.Id,
            runId,
            number,
            BlueprintJson.SchemaVersion,
            request.UserId,
            NowUtc);
        var document = createDocument(blueprint.Id, number);
        await WriteAsync(project, created, document, cancellationToken);
        database.BlueprintVersions.Add(created);
        if (project.Status != ProjectStatus.BlueprintReview)
        {
            // A review can start straight from a finished analysis or from the questions.
            project.TransitionTo(ProjectStatus.BlueprintReview, NowUtc);
        }

        activity.Audit(auditAction, "blueprint_version", created.Id, project.OrganizationId, project.Id, new { number });
        await SaveOrRemoveAsync(created, null, cancellationToken);
        return await ToDetailAsync(project.Id, created, document, cancellationToken);
    }

    private async Task WriteAsync(
        Project project,
        BlueprintVersion version,
        BlueprintDocument document,
        CancellationToken cancellationToken)
    {
        var content = JsonSerializer.SerializeToUtf8Bytes(document, BlueprintJson.Options);
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        var key = $"org/{project.OrganizationId:N}/project/{project.Id:N}/blueprint/{version.Id:N}/{hash}.json";
        version.SetContent(key, hash, NowUtc);
        await storage.PutAsync(key, new MemoryStream(content), "application/json", cancellationToken);
    }

    private async Task SaveOrRemoveAsync(
        BlueprintVersion version,
        string? previousKey,
        CancellationToken cancellationToken)
    {
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch when (version.StorageKey != previousKey)
        {
            await storage.DeleteAsync(version.StorageKey, CancellationToken.None);
            throw;
        }
    }

    private Task<BlueprintDocument> ReadAsync(BlueprintVersion version, CancellationToken cancellationToken) =>
        reader.ReadAsync(version, cancellationToken);

    private IQueryable<BlueprintVersion> Versions(Guid projectId) =>
        database.BlueprintVersions.Where(version => database.Blueprints.Any(
            blueprint => blueprint.Id == version.BlueprintId && blueprint.ProjectId == projectId));

    private async Task<BlueprintVersion> FindAsync(Guid projectId, Guid versionId, CancellationToken cancellationToken) =>
        await Versions(projectId).FirstOrDefaultAsync(version => version.Id == versionId, cancellationToken)
        ?? throw new ResourceNotFoundException("Blueprint version");

    private async Task<Project> RequireEditableAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Member, cancellationToken);
        project.EnsureDesignChangeAllowed();
        return project;
    }

    private async Task<BlueprintDetailDto> ToDetailAsync(
        Guid projectId,
        BlueprintVersion version,
        BlueprintDocument document,
        CancellationToken cancellationToken)
    {
        var isOutdated = await database.AnalysisRuns.AnyAsync(
            run => run.ProjectId == projectId
                && run.Status == AnalysisRunStatus.Completed
                && run.CreatedAtUtc > database.AnalysisRuns
                    .Where(source => source.Id == version.RunId)
                    .Select(source => source.CreatedAtUtc)
                    .FirstOrDefault(),
            cancellationToken);
        var dtos = await ToDtosAsync([version], cancellationToken);
        return new BlueprintDetailDto(dtos[0], isOutdated, document, BlueprintRules.FindIssues(document));
    }

    private async Task<List<BlueprintVersionDto>> ToDtosAsync(
        List<BlueprintVersion> versions,
        CancellationToken cancellationToken)
    {
        var people = await users.GetAsync(
            [.. versions.Select(version => version.ApprovedByUserId).OfType<Guid>().Distinct()],
            cancellationToken);
        return versions.ConvertAll(version => new BlueprintVersionDto(
            version.Id,
            version.VersionNumber,
            version.Status,
            version.ContentHash,
            version.CreatedAtUtc,
            version.UpdatedAtUtc,
            version.ApprovedByUserId is { } userId ? people.GetValueOrDefault(userId)?.DisplayName : null,
            version.ApprovedAtUtc,
            Convert.ToBase64String(version.RowVersion)));
    }
}
