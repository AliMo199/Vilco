using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Common;
using Vilco.Application.Jobs;
using Vilco.Application.Usage;
using Vilco.Domain.Analysis;
using Vilco.Domain.DesignAssets;
using Vilco.Domain.Jobs;
using Vilco.Domain.Organizations;
using Vilco.Domain.Projects;

namespace Vilco.Application.Analysis;

public sealed record AnalysisOptionsDto(
    ExternalProvider? ExternalProvider,
    bool ExternalAllowed,
    int MaxScreensPerRun,
    decimal MaxCostPerRunUsd);

public sealed record AiConsentRequest(string? Provider);

public sealed record StartAnalysisRequest(AnalysisMode Mode);

public sealed record AnalysisRunSummaryDto(
    Guid Id,
    AnalysisMode Mode,
    string? Provider,
    string? Model,
    AnalysisRunStatus Status,
    string? FailureSummary,
    DateTime CreatedAtUtc,
    DateTime? CompletedAtUtc);

public sealed record ScreenSummaryDto(
    Guid Id,
    Guid AssetId,
    string Name,
    string Purpose,
    int Width,
    int Height,
    ScreenStatus Status,
    string? FailureSummary,
    ReviewStatus ReviewStatus,
    int ElementCount,
    int PendingCount);

public sealed record TokenDto(
    Guid Id,
    string Category,
    string Name,
    string Value,
    int UsageCount,
    bool IsEdited,
    ReviewStatus ReviewStatus,
    string RowVersion);

public sealed record ScreenLinkDto(
    Guid Id,
    Guid FromScreenId,
    Guid ElementId,
    string ElementName,
    Guid ToScreenId,
    string Reason,
    ReviewStatus ReviewStatus,
    string RowVersion);

public sealed record AnalysisRunDto(
    AnalysisRunSummaryDto Run,
    bool IsEditable,
    decimal EstimatedCostUsd,
    IReadOnlyList<ScreenSummaryDto> Screens,
    IReadOnlyList<TokenDto> Tokens,
    IReadOnlyList<ScreenLinkDto> Links,
    IReadOnlyList<SharedPatternData> SharedPatterns);

public sealed record ElementDto(
    Guid Id,
    Guid? ParentId,
    string Type,
    string Name,
    string? Text,
    BoundsData Bounds,
    EvidenceStatus EvidenceStatus,
    string? Confidence,
    ReviewStatus ReviewStatus,
    string RowVersion);

public sealed record ScreenDto(
    ScreenSummaryDto Screen,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<ElementDto> Elements,
    string RowVersion);

public sealed record ReviewScreenRequest(string? Name, string? Purpose, ReviewStatus ReviewStatus, string? RowVersion);

public sealed record ElementRequest(
    string? Type,
    string? Name,
    string? Text,
    BoundsData? Bounds,
    ReviewStatus ReviewStatus,
    string? RowVersion);

public sealed record ReviewTokenRequest(string? Value, ReviewStatus ReviewStatus, string? RowVersion);

public sealed record ReviewLinkRequest(ReviewStatus ReviewStatus, string? RowVersion);

public sealed class AnalysisService(
    IVilcoDbContext database,
    AccessControl access,
    ActivityRecorder activity,
    IRequestContext request,
    IAiOrchestrator ai,
    AnalysisLimits limits,
    IEnumerable<IJobHandler> handlers,
    UsageService usage,
    TimeProvider clock)
{
    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public async Task<AnalysisOptionsDto> GetOptionsAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        var provider = await FindProviderAsync(cancellationToken);
        var allowed = provider is not null
            && await HasConsentAsync(project.OrganizationId, provider.Provider, cancellationToken);
        return new AnalysisOptionsDto(provider, allowed, limits.MaxScreensPerRun, limits.MaxCostPerRunUsd);
    }

    /// <summary>Allows the named provider, or withdraws permission when it is null.</summary>
    public async Task SetConsentAsync(Guid organizationId, AiConsentRequest input, CancellationToken cancellationToken)
    {
        await access.RequireOrganizationAsync(organizationId, OrganizationRole.Admin, cancellationToken);
        if (input.Provider is not null && (await FindProviderAsync(cancellationToken))?.Provider != input.Provider)
        {
            throw new RequestInvalidException("provider", "This AI provider is not available.");
        }

        var organization = await database.Organizations.FirstAsync(
            candidate => candidate.Id == organizationId,
            cancellationToken);
        organization.SetExternalAiConsent(input.Provider, request.UserId, NowUtc);
        activity.Audit(
            input.Provider is null ? "ai_consent.withdrawn" : "ai_consent.granted",
            "organization",
            organizationId,
            organizationId,
            metadata: new { input.Provider });
        await database.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Starts an analysis. Repeating an idempotency key returns the run it created.</summary>
    public async Task<AnalysisRunSummaryDto> StartAsync(
        Guid projectId,
        StartAnalysisRequest input,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Member, cancellationToken);
        var mode = Validate.DefinedEnum(input.Mode, "mode");
        var key = Validate.OptionalText(idempotencyKey, "Idempotency-Key", 100);
        if (key.Length == 0)
        {
            key = Guid.NewGuid().ToString("N");
        }

        var existing = await database.AnalysisRuns.AsNoTracking().FirstOrDefaultAsync(
            run => run.ProjectId == projectId && run.IdempotencyKey == key,
            cancellationToken);
        if (existing is not null)
        {
            return ToDto(existing);
        }

        var provider = mode == AnalysisMode.External
            ? await RequireAllowedProviderAsync(project.OrganizationId, cancellationToken)
            : null;
        var assets = await LoadAssetsAsync(projectId, cancellationToken);
        project.TransitionTo(ProjectStatus.Processing, NowUtc);

        var run = DesignAnalysisRun.Start(
            projectId,
            mode,
            provider?.Provider,
            provider?.Model,
            key,
            request.UserId,
            NowUtc);
        await usage.ReserveAnalysisAsync(
            project.OrganizationId,
            projectId,
            run.Id,
            request.UserId,
            assets.Count,
            provider is not null,
            cancellationToken);
        database.AnalysisRuns.Add(run);
        for (var position = 0; position < assets.Count; position++)
        {
            var asset = assets[position];
            var screen = DesignScreen.Create(
                run.Id,
                asset.Id,
                position,
                Path.GetFileNameWithoutExtension(asset.OriginalFileName),
                asset.Width,
                asset.Height);
            database.DesignScreens.Add(screen);
            database.Jobs.Add(CreateJob(projectId, JobTypes.AnalyzeScreen, screen.Id, NowUtc));
        }

        // Slightly later than the screens, so an idle worker does not pick it up first.
        var finalize = CreateJob(projectId, JobTypes.FinalizeAnalysis, run.Id, NowUtc.AddMilliseconds(5));
        database.Jobs.Add(finalize);
        activity.Audit(
            "analysis.started",
            "analysis",
            run.Id,
            project.OrganizationId,
            projectId,
            new { mode = mode.ToString(), provider?.Provider, screens = assets.Count });
        activity.Publish(
            "DesignAnalysisRequested",
            projectId,
            finalize.Id,
            new { runId = run.Id, mode = mode.ToString(), assetIds = assets.Select(asset => asset.Id) });
        await database.SaveChangesAsync(cancellationToken);
        return ToDto(run);
    }

    public async Task<Page<AnalysisRunSummaryDto>> ListAsync(
        Guid projectId,
        int pageNumber,
        int pageSize,
        CancellationToken cancellationToken)
    {
        await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        var page = await database.AnalysisRuns.AsNoTracking()
            .Where(run => run.ProjectId == projectId)
            .OrderByDescending(run => run.CreatedAtUtc)
            .ThenBy(run => run.Id)
            .ToPageAsync(pageNumber, pageSize, cancellationToken);
        return new Page<AnalysisRunSummaryDto>(
            [.. page.Items.Select(ToDto)],
            page.PageNumber,
            page.PageSize,
            page.TotalCount);
    }

    public async Task<AnalysisRunDto> GetAsync(Guid projectId, Guid runId, CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        var run = await FindRunAsync(projectId, runId, cancellationToken);
        var screens = await database.DesignScreens.AsNoTracking()
            .Where(screen => screen.RunId == runId)
            .OrderBy(screen => screen.Position)
            .Select(screen => new
            {
                Screen = screen,
                Count = database.DesignElements.Count(element => element.ScreenId == screen.Id),
                Pending = database.DesignElements.Count(element =>
                    element.ScreenId == screen.Id && element.ReviewStatus == ReviewStatus.Pending),
            })
            .ToListAsync(cancellationToken);
        var tokens = await database.DesignTokens.AsNoTracking()
            .Where(token => token.RunId == runId)
            .OrderBy(token => token.Category)
            .ThenBy(token => token.Name)
            .ToListAsync(cancellationToken);
        var links = await database.ScreenLinks.AsNoTracking()
            .Where(link => link.RunId == runId)
            .Join(
                database.DesignElements,
                link => link.ElementId,
                element => element.Id,
                (link, element) => new { Link = link, element.Name })
            .OrderBy(row => row.Name)
            .ToListAsync(cancellationToken);
        var cost = await database.ModelExecutions
            .Where(execution => execution.RunId == runId)
            .SumAsync(execution => execution.EstimatedCostUsd, cancellationToken);
        return new AnalysisRunDto(
            ToDto(run),
            await IsEditableAsync(project, run, cancellationToken),
            cost,
            [.. screens.Select(row => ToDto(row.Screen, row.Count, row.Pending))],
            [.. tokens.Select(token => new TokenDto(
                token.Id,
                token.Category,
                token.Name,
                token.Value,
                token.UsageCount,
                token.IsEdited,
                token.ReviewStatus,
                Convert.ToBase64String(token.RowVersion)))],
            [.. links.Select(row => new ScreenLinkDto(
                row.Link.Id,
                row.Link.FromScreenId,
                row.Link.ElementId,
                row.Name,
                row.Link.ToScreenId,
                row.Link.Reason,
                row.Link.ReviewStatus,
                Convert.ToBase64String(row.Link.RowVersion)))],
            JsonSerializer.Deserialize<IReadOnlyList<SharedPatternData>>(run.SharedPatternsJson, AnalysisJson.Options)!);
    }

    public async Task<ScreenDto> GetScreenAsync(
        Guid projectId,
        Guid runId,
        Guid screenId,
        CancellationToken cancellationToken)
    {
        await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        await FindRunAsync(projectId, runId, cancellationToken);
        var screen = await FindScreenAsync(runId, screenId, cancellationToken);
        var elements = await database.DesignElements.AsNoTracking()
            .Where(element => element.ScreenId == screenId)
            .OrderBy(element => element.Position)
            .ToListAsync(cancellationToken);
        return new ScreenDto(
            ToDto(screen, elements.Count, elements.Count(element => element.ReviewStatus == ReviewStatus.Pending)),
            JsonSerializer.Deserialize<IReadOnlyList<string>>(screen.WarningsJson, AnalysisJson.Options)!,
            [.. elements.Select(ToDto)],
            Convert.ToBase64String(screen.RowVersion));
    }

    public async Task CancelAsync(Guid projectId, Guid runId, CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Member, cancellationToken);
        var run = await FindRunAsync(projectId, runId, cancellationToken);
        if (run.Status != AnalysisRunStatus.Running)
        {
            throw new ConflictException("analysis_finished", "This analysis has already finished.");
        }

        var subjects = await database.DesignScreens
            .Where(screen => screen.RunId == runId)
            .Select(screen => screen.Id)
            .ToListAsync(cancellationToken);
        subjects.Add(runId);
        var jobs = await database.Jobs
            .Where(job => job.ProjectId == projectId && subjects.Contains(job.SubjectId))
            .ToListAsync(cancellationToken);
        foreach (var job in jobs.Where(job => !job.IsTerminal))
        {
            job.RequestCancellation(NowUtc);
            if (job.IsTerminal)
            {
                await handlers.Single(handler => handler.JobType == job.Type).OnAbandonedAsync(job, cancellationToken);
            }
        }

        activity.Audit("analysis.cancelled", "analysis", runId, project.OrganizationId, projectId);
        await database.SaveChangesAsync(cancellationToken);
    }

    public async Task ReviewScreenAsync(
        Guid projectId,
        Guid runId,
        Guid screenId,
        ReviewScreenRequest input,
        CancellationToken cancellationToken)
    {
        await RequireEditableRunAsync(projectId, runId, cancellationToken);
        var screen = await FindScreenAsync(runId, screenId, cancellationToken);
        EnsureCurrent(input.RowVersion, screen.RowVersion);
        screen.Review(
            Validate.RequiredText(input.Name, "name", DesignScreen.NameMaxLength),
            Validate.OptionalText(input.Purpose, "purpose", DesignScreen.PurposeMaxLength),
            Validate.DefinedEnum(input.ReviewStatus, "reviewStatus"));
        await database.SaveChangesAsync(cancellationToken);
    }

    public async Task<ElementDto> ReviewElementAsync(
        Guid projectId,
        Guid runId,
        Guid screenId,
        Guid elementId,
        ElementRequest input,
        CancellationToken cancellationToken)
    {
        await RequireEditableRunAsync(projectId, runId, cancellationToken);
        await FindScreenAsync(runId, screenId, cancellationToken);
        var element = await database.DesignElements.FirstOrDefaultAsync(
            candidate => candidate.Id == elementId && candidate.ScreenId == screenId,
            cancellationToken)
            ?? throw new ResourceNotFoundException("Element");
        EnsureCurrent(input.RowVersion, element.RowVersion);
        var (type, name, text, bounds) = ReadContent(input);
        element.Review(type, name, text, bounds, Validate.DefinedEnum(input.ReviewStatus, "reviewStatus"));
        await database.SaveChangesAsync(cancellationToken);
        return ToDto(element);
    }

    public async Task<ElementDto> AddElementAsync(
        Guid projectId,
        Guid runId,
        Guid screenId,
        ElementRequest input,
        CancellationToken cancellationToken)
    {
        await RequireEditableRunAsync(projectId, runId, cancellationToken);
        await FindScreenAsync(runId, screenId, cancellationToken);
        var count = await database.DesignElements.CountAsync(element => element.ScreenId == screenId, cancellationToken);
        if (count >= AnalysisRules.MaxElements)
        {
            throw new ConflictException("element_limit", $"A screen can hold at most {AnalysisRules.MaxElements} elements.");
        }

        var (type, name, text, bounds) = ReadContent(input);
        var element = DesignElement.AddedByUser(screenId, count, type, name, text, bounds);
        database.DesignElements.Add(element);
        await database.SaveChangesAsync(cancellationToken);
        return ToDto(element);
    }

    /// <summary>Accepts every element that has not been reviewed yet, leaving earlier decisions alone.</summary>
    public async Task AcceptRemainingAsync(
        Guid projectId,
        Guid runId,
        Guid screenId,
        CancellationToken cancellationToken)
    {
        await RequireEditableRunAsync(projectId, runId, cancellationToken);
        await FindScreenAsync(runId, screenId, cancellationToken);
        var pending = await database.DesignElements
            .Where(element => element.ScreenId == screenId && element.ReviewStatus == ReviewStatus.Pending)
            .ToListAsync(cancellationToken);
        pending.ForEach(element => element.Accept());
        await database.SaveChangesAsync(cancellationToken);
    }

    public async Task ReviewTokenAsync(
        Guid projectId,
        Guid runId,
        Guid tokenId,
        ReviewTokenRequest input,
        CancellationToken cancellationToken)
    {
        await RequireEditableRunAsync(projectId, runId, cancellationToken);
        var token = await database.DesignTokens.FirstOrDefaultAsync(
            candidate => candidate.Id == tokenId && candidate.RunId == runId,
            cancellationToken)
            ?? throw new ResourceNotFoundException("Design token");
        EnsureCurrent(input.RowVersion, token.RowVersion);
        var value = Validate.RequiredText(input.Value, "value", DesignToken.ValueMaxLength).ToLowerInvariant();
        if (!AnalysisRules.IsValidTokenValue(token.Category, value))
        {
            throw new RequestInvalidException(
                "value",
                token.Category == "color" ? "Use a color such as #1f4fd8." : "Use a size such as 16px.");
        }

        token.Review(value, Validate.DefinedEnum(input.ReviewStatus, "reviewStatus"));
        await database.SaveChangesAsync(cancellationToken);
    }

    public async Task ReviewLinkAsync(
        Guid projectId,
        Guid runId,
        Guid linkId,
        ReviewLinkRequest input,
        CancellationToken cancellationToken)
    {
        await RequireEditableRunAsync(projectId, runId, cancellationToken);
        var link = await database.ScreenLinks.FirstOrDefaultAsync(
            candidate => candidate.Id == linkId && candidate.RunId == runId,
            cancellationToken)
            ?? throw new ResourceNotFoundException("Navigation link");
        EnsureCurrent(input.RowVersion, link.RowVersion);
        link.Review(Validate.DefinedEnum(input.ReviewStatus, "reviewStatus"));
        await database.SaveChangesAsync(cancellationToken);
    }

    private static (string Type, string Name, string? Text, ElementBounds Bounds) ReadContent(ElementRequest input)
    {
        var type = Validate.RequiredText(input.Type, "type", 40);
        if (!AnalysisRules.ElementTypes.Contains(type))
        {
            throw new RequestInvalidException("type", "This element type is not supported.");
        }

        var name = Validate.RequiredText(input.Name, "name", DesignElement.NameMaxLength);
        var text = Validate.OptionalText(input.Text, "text", DesignElement.TextMaxLength);
        if (input.Bounds is null || !AnalysisRules.ToBounds(input.Bounds).IsValid)
        {
            throw new RequestInvalidException("bounds", "The element must lie inside the screen.");
        }

        return (type, name, text.Length == 0 ? null : text, AnalysisRules.ToBounds(input.Bounds));
    }

    private static void EnsureCurrent(string? supplied, byte[] current)
    {
        if (!string.Equals(supplied, Convert.ToBase64String(current), StringComparison.Ordinal))
        {
            throw new ConflictException("stale_version", "Someone else changed this. Reload and try again.");
        }
    }

    private static AnalysisRunSummaryDto ToDto(DesignAnalysisRun run) => new(
        run.Id,
        run.Mode,
        run.Provider,
        run.Model,
        run.Status,
        run.FailureSummary,
        run.CreatedAtUtc,
        run.CompletedAtUtc);

    private static ScreenSummaryDto ToDto(DesignScreen screen, int elementCount, int pendingCount) => new(
        screen.Id,
        screen.AssetId,
        screen.Name,
        screen.Purpose,
        screen.Width,
        screen.Height,
        screen.Status,
        screen.FailureSummary,
        screen.ReviewStatus,
        elementCount,
        pendingCount);

    private static ElementDto ToDto(DesignElement element) => new(
        element.Id,
        element.ParentId,
        element.Type,
        element.Name,
        element.Text,
        new BoundsData(element.X, element.Y, element.Width, element.Height),
        element.EvidenceStatus,
        element.Confidence,
        element.ReviewStatus,
        Convert.ToBase64String(element.RowVersion));

    private PlatformJob CreateJob(Guid projectId, string type, Guid subjectId, DateTime availableAtUtc) =>
        PlatformJob.Create(projectId, type, subjectId, $"{type}:{subjectId:N}", request.CorrelationId, availableAtUtc);

    /// <summary>A stopped AI service only disables external analysis.</summary>
    private async Task<ExternalProvider?> FindProviderAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await ai.GetProviderAsync(cancellationToken);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private Task<bool> HasConsentAsync(Guid organizationId, string provider, CancellationToken cancellationToken) =>
        database.Organizations.AnyAsync(
            organization => organization.Id == organizationId && organization.ExternalAiProvider == provider,
            cancellationToken);

    private async Task<ExternalProvider> RequireAllowedProviderAsync(
        Guid organizationId,
        CancellationToken cancellationToken)
    {
        var provider = await FindProviderAsync(cancellationToken)
            ?? throw new ConflictException("ai_not_configured", "No external AI provider is available.");
        if (!await HasConsentAsync(organizationId, provider.Provider, cancellationToken))
        {
            throw new ConflictException(
                "ai_consent_required",
                "An organization admin must first allow screens to be sent to this AI provider.");
        }

        return provider;
    }

    private async Task<List<DesignAsset>> LoadAssetsAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var assets = await database.DesignAssets.AsNoTracking()
            .Where(asset => asset.ProjectId == projectId && asset.DeletedAtUtc == null)
            .OrderBy(asset => asset.CreatedAtUtc)
            .ThenBy(asset => asset.Id)
            .ToListAsync(cancellationToken);
        if (assets.Any(asset => asset.ProcessingStatus == AssetProcessingStatus.Pending))
        {
            throw new ConflictException("assets_pending", "Wait until every design file has been checked.");
        }

        assets.RemoveAll(asset => asset.ProcessingStatus != AssetProcessingStatus.Ready);
        if (assets.Count == 0)
        {
            throw new ConflictException("no_assets", "Upload at least one design file first.");
        }

        return assets.Count <= limits.MaxScreensPerRun
            ? assets
            : throw new ConflictException(
                "too_many_screens",
                $"An analysis can cover at most {limits.MaxScreensPerRun} design files.");
    }

    private async Task<DesignAnalysisRun> FindRunAsync(Guid projectId, Guid runId, CancellationToken cancellationToken) =>
        await database.AnalysisRuns.FirstOrDefaultAsync(
            run => run.Id == runId && run.ProjectId == projectId,
            cancellationToken)
        ?? throw new ResourceNotFoundException("Analysis");

    private async Task<DesignScreen> FindScreenAsync(Guid runId, Guid screenId, CancellationToken cancellationToken) =>
        await database.DesignScreens.FirstOrDefaultAsync(
            screen => screen.Id == screenId && screen.RunId == runId,
            cancellationToken)
        ?? throw new ResourceNotFoundException("Screen");

    private async Task RequireEditableRunAsync(Guid projectId, Guid runId, CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Member, cancellationToken);
        var run = await FindRunAsync(projectId, runId, cancellationToken);
        if (!await IsEditableAsync(project, run, cancellationToken))
        {
            throw new ConflictException("analysis_read_only", "Only the latest finished analysis can be changed.");
        }
    }

    private async Task<bool> IsEditableAsync(
        Project project,
        DesignAnalysisRun run,
        CancellationToken cancellationToken) =>
        run.Status == AnalysisRunStatus.Completed
        && project.Status != ProjectStatus.Archived
        && !ProjectStatusTransitions.IsActive(project.Status)
        && !await database.AnalysisRuns.AnyAsync(
            other => other.ProjectId == project.Id
                && other.Status == AnalysisRunStatus.Completed
                && other.CreatedAtUtc > run.CreatedAtUtc,
            cancellationToken);
}
