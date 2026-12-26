using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Ai;
using Vilco.Application.Common;
using Vilco.Application.Jobs;
using Vilco.Application.Usage;
using Vilco.Domain.Analysis;
using Vilco.Domain.DesignAssets;
using Vilco.Domain.Jobs;
using Vilco.Domain.Operations;
using Vilco.Domain.Projects;

namespace Vilco.Application.Analysis;

/// <summary>
/// Stores each stage's result under a fixed key. A retried job reuses finished stages, so a paid model call
/// is not repeated because a later step failed.
/// </summary>
public sealed class AnalysisArtifacts(IVilcoDbContext database, IObjectStorage storage, TimeProvider clock)
{
    public async Task<T?> FindAsync<T>(string key, CancellationToken cancellationToken)
        where T : class
    {
        await using var content = await storage.OpenReadAsync(key, cancellationToken);
        return content is null
            ? null
            : await JsonSerializer.DeserializeAsync<T>(content, AnalysisJson.Options, cancellationToken);
    }

    public async Task<T> GetOrCreateAsync<T>(
        string key,
        Func<Task<T>> createAsync,
        CancellationToken cancellationToken)
        where T : class
    {
        if (await FindAsync<T>(key, cancellationToken) is { } existing)
        {
            return existing;
        }

        var created = await createAsync();
        var content = JsonSerializer.SerializeToUtf8Bytes(created, AnalysisJson.Options);
        await storage.PutAsync(key, new MemoryStream(content), "application/json", cancellationToken);
        return created;
    }

    public void Register<T>(Guid runId, Guid? screenId, string kind, string key, T value) =>
        database.AnalysisArtifacts.Add(new AnalysisArtifact
        {
            RunId = runId,
            ScreenId = screenId,
            Kind = kind,
            SchemaVersion = AnalysisRules.SchemaVersion,
            StorageKey = key,
            Sha256 = Convert.ToHexStringLower(
                SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, AnalysisJson.Options))),
            CreatedAtUtc = clock.GetUtcNow().UtcDateTime,
        });

    public static string ObservationsKey(Guid organizationId, Guid projectId, DesignScreen screen) =>
        Key(organizationId, projectId, screen.RunId, $"{screen.Id:N}/observations");

    public static string AnalysisKey(Guid organizationId, Guid projectId, DesignScreen screen) =>
        Key(organizationId, projectId, screen.RunId, $"{screen.Id:N}/analysis");

    public static string CrossScreenKey(Guid organizationId, Guid projectId, Guid runId) =>
        Key(organizationId, projectId, runId, "cross-screen");

    private static string Key(Guid organizationId, Guid projectId, Guid runId, string name) =>
        $"org/{organizationId:N}/project/{projectId:N}/analysis/{runId:N}/{name}.json";
}

/// <summary>Analyzes one screen, so that screens run in parallel and fail separately.</summary>
public sealed class AnalyzeScreenHandler(
    IVilcoDbContext database,
    IObjectStorage storage,
    IDesignProcessor processor,
    UsageService usage,
    IAiOrchestrator ai,
    AiConnectionService connections,
    IModelExecutionLog executionLog,
    AnalysisArtifacts artifacts,
    AnalysisLimits limits,
    TimeProvider clock) : IJobHandler
{
    public string JobType => JobTypes.AnalyzeScreen;

    public TimeSpan Timeout => TimeSpan.FromMinutes(15);

    public async Task ExecuteAsync(PlatformJob job, CancellationToken cancellationToken)
    {
        var screen = await database.DesignScreens.FirstOrDefaultAsync(
            candidate => candidate.Id == job.SubjectId,
            cancellationToken);
        if (screen is not { Status: ScreenStatus.Pending })
        {
            return;
        }

        var run = await database.AnalysisRuns.FirstAsync(candidate => candidate.Id == screen.RunId, cancellationToken);
        var organizationId = await database.Projects
            .Where(project => project.Id == run.ProjectId)
            .Select(project => project.OrganizationId)
            .FirstAsync(cancellationToken);
        var image = await ReadImageAsync(screen.AssetId, cancellationToken);

        var observationKey = AnalysisArtifacts.ObservationsKey(organizationId, run.ProjectId, screen);
        var observation = await artifacts.GetOrCreateAsync(
            observationKey,
            () => processor.ObserveAsync(new MemoryStream(image), cancellationToken),
            cancellationToken);

        var analysis = observation.LocalAnalysis;
        var analysisKey = AnalysisArtifacts.AnalysisKey(organizationId, run.ProjectId, screen);
        if (run.Mode == AnalysisMode.External)
        {
            analysis = await artifacts.GetOrCreateAsync(
                analysisKey,
                () => AskProviderAsync(job, run, screen, organizationId, image, observation.Observations, cancellationToken),
                cancellationToken);
        }
        else
        {
            EnsureValid(analysis);
            await artifacts.GetOrCreateAsync(analysisKey, () => Task.FromResult(analysis), cancellationToken);
        }

        SaveElements(screen, analysis, observation.Observations);
        artifacts.Register(run.Id, screen.Id, "observations", observationKey, observation);
        artifacts.Register(run.Id, screen.Id, "screen-analysis", analysisKey, analysis);
    }

    public async Task OnAbandonedAsync(PlatformJob job, CancellationToken cancellationToken)
    {
        var screen = await database.DesignScreens.FirstOrDefaultAsync(
            candidate => candidate.Id == job.SubjectId,
            cancellationToken);
        if (screen is not { Status: ScreenStatus.Pending })
        {
            return;
        }

        if (job.Status == JobStatus.Cancelled)
        {
            screen.MarkCancelled();
        }
        else
        {
            screen.MarkFailed(job.FailureSummary ?? "This screen could not be analyzed.");
        }
    }

    private static void EnsureValid(ScreenAnalysis analysis)
    {
        var problems = AnalysisRules.FindProblems(analysis);
        if (problems.Count > 0)
        {
            throw new PermanentJobException("invalid_analysis", "The analysis result was not valid.");
        }
    }

    private static string? DescribeStyle(RegionObservation? region, TextObservation? text)
    {
        if (region is null && text is null)
        {
            return null;
        }

        return JsonSerializer.Serialize(
            new ElementStyle(
                Color(region?.Fill),
                Color(region?.Border),
                region?.RadiusPixels,
                Color(text?.Color),
                text?.HeightPixels),
            AnalysisJson.Options);

        static string? Color(string? value) =>
            value is not null && AnalysisRules.IsValidTokenValue("color", value) ? value : null;
    }

    private static string DescribeFailure(string? code) => code switch
    {
        "ai_unavailable" => "The AI service is not responding.",
        "ai_rejected" => "The AI service rejected the request. Test the connection in the settings of the organization.",
        "ai_refused" => "The AI service declined to analyze this screen.",
        "ai_truncated" => "This screen is too complex for the configured model.",
        _ => "The AI service returned an unusable answer.",
    };

    private async Task<ScreenAnalysis> AskProviderAsync(
        PlatformJob job,
        DesignAnalysisRun run,
        DesignScreen screen,
        Guid organizationId,
        byte[] image,
        ScreenObservations observations,
        CancellationToken cancellationToken)
    {
        // The connection can change after the job was queued.
        var connection = await database.AiConnections.AsNoTracking().FirstOrDefaultAsync(
            candidate => candidate.OrganizationId == organizationId,
            cancellationToken);
        if (connection is null || connection.Revision != run.AiRevision)
        {
            throw new PermanentJobException(
                "ai_connection_changed",
                "The AI service was changed or removed after this analysis started. Start a new one.");
        }

        var data = connections.Open(connection)
            ?? throw new PermanentJobException("ai_key_unreadable", "An admin must enter the API key of the AI service again.");

        var spent = await database.ModelExecutions
            .Where(execution => execution.RunId == run.Id)
            .SumAsync(execution => execution.EstimatedCostUsd, cancellationToken);
        if (spent >= limits.MaxCostPerRunUsd)
        {
            throw new PermanentJobException("budget_exceeded", "This analysis reached its cost limit.");
        }

        try
        {
            await usage.EnsureAiBudgetAsync(organizationId, cancellationToken);
        }
        catch (QuotaExceededException exceeded)
        {
            throw new PermanentJobException("budget_exceeded", exceeded.Message);
        }

        var result = await ai.AnalyzeScreenAsync(data, image, observations, cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        await executionLog.RecordAsync(
            [.. result.Executions.Select(execution => new ModelExecution
            {
                ProjectId = run.ProjectId,
                RunId = run.Id,
                ScreenId = screen.Id,
                Provider = execution.Provider,
                Model = execution.Model,
                PromptVersion = execution.PromptVersion,
                Outcome = execution.Outcome,
                InputTokens = execution.InputTokens,
                OutputTokens = execution.OutputTokens,
                EstimatedCostUsd = execution.EstimatedCostUsd,
                LatencyMs = execution.LatencyMs,
                ProviderRequestId = execution.RequestId,
                CorrelationId = job.CorrelationId,
                OccurredAtUtc = now,
            })],
            CancellationToken.None);

        if (result.Analysis is null)
        {
            var code = result.FailureCode ?? "ai_failed";
            throw result.Retryable
                ? new TransientJobException(code, DescribeFailure(code))
                : new PermanentJobException(code, DescribeFailure(code));
        }

        EnsureValid(result.Analysis);
        return result.Analysis;
    }

    private async Task<byte[]> ReadImageAsync(Guid assetId, CancellationToken cancellationToken)
    {
        var key = await database.AssetVariants
            .Where(variant => variant.AssetId == assetId && variant.Kind == AssetVariantKind.Normalized)
            .Select(variant => variant.StorageKey)
            .FirstOrDefaultAsync(cancellationToken);
        await using var content = key is null ? null : await storage.OpenReadAsync(key, cancellationToken);
        if (content is null)
        {
            throw new PermanentJobException("image_missing", "The image for this screen is no longer available.");
        }

        var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    private void SaveElements(DesignScreen screen, ScreenAnalysis analysis, ScreenObservations observations)
    {
        var regions = observations.Regions.ToDictionary(region => region.Id, StringComparer.Ordinal);
        var texts = observations.Texts.ToDictionary(text => text.Id, StringComparer.Ordinal);
        var ids = analysis.Elements.ToDictionary(element => element.Key, _ => Guid.CreateVersion7(), StringComparer.Ordinal);
        for (var position = 0; position < analysis.Elements.Count; position++)
        {
            var element = analysis.Elements[position];
            database.DesignElements.Add(DesignElement.FromAnalysis(
                ids[element.Key],
                screen.Id,
                element.ParentKey is null ? null : ids[element.ParentKey],
                element.Key,
                position,
                element.Type,
                element.Name,
                element.Text,
                AnalysisRules.ToBounds(element.Bounds),
                element.EvidenceStatus == "observed" ? EvidenceStatus.Observed : EvidenceStatus.Inferred,
                element.Confidence,
                DescribeStyle(
                    element.EvidenceIds.Select(regions.GetValueOrDefault).FirstOrDefault(region => region is not null),
                    element.EvidenceIds.Select(texts.GetValueOrDefault).FirstOrDefault(text => text is not null))));
        }

        screen.MarkReady(
            analysis.Name,
            analysis.Purpose,
            JsonSerializer.Serialize(analysis.Warnings, AnalysisJson.Options));
    }
}

/// <summary>Waits for every screen, then compares them and moves the project forward.</summary>
public sealed class FinalizeAnalysisHandler(
    IVilcoDbContext database,
    IDesignProcessor processor,
    AnalysisArtifacts artifacts,
    TimeProvider clock) : IJobHandler
{
    public string JobType => JobTypes.FinalizeAnalysis;

    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public async Task ExecuteAsync(PlatformJob job, CancellationToken cancellationToken)
    {
        var run = await database.AnalysisRuns.FirstAsync(candidate => candidate.Id == job.SubjectId, cancellationToken);
        if (run.Status != AnalysisRunStatus.Running)
        {
            return;
        }

        var screens = await database.DesignScreens
            .Where(screen => screen.RunId == run.Id)
            .OrderBy(screen => screen.Position)
            .ToListAsync(cancellationToken);
        if (screens.Any(screen => screen.Status == ScreenStatus.Pending))
        {
            throw new JobNotReadyException();
        }

        var project = await database.Projects.FirstAsync(candidate => candidate.Id == run.ProjectId, cancellationToken);
        var ready = screens.Where(screen => screen.Status == ScreenStatus.Ready).ToList();
        if (ready.Count == 0)
        {
            run.Fail("None of the screens could be analyzed.", NowUtc);
            project.TransitionTo(ProjectStatus.Failed, NowUtc);
            return;
        }

        var inputs = new List<CrossScreenInput>();
        foreach (var screen in ready)
        {
            var observation = await artifacts.FindAsync<Observation>(
                AnalysisArtifacts.ObservationsKey(project.OrganizationId, project.Id, screen),
                cancellationToken);
            var analysis = await artifacts.FindAsync<ScreenAnalysis>(
                AnalysisArtifacts.AnalysisKey(project.OrganizationId, project.Id, screen),
                cancellationToken);
            if (observation is null || analysis is null)
            {
                throw new PermanentJobException("artifact_missing", "Part of the analysis result is missing.");
            }

            inputs.Add(new CrossScreenInput(screen.Id, observation.Observations, analysis));
        }

        var key = AnalysisArtifacts.CrossScreenKey(project.OrganizationId, project.Id, run.Id);
        var comparison = await artifacts.GetOrCreateAsync(
            key,
            () => processor.CompareAsync(inputs, cancellationToken),
            cancellationToken);
        await SaveComparisonAsync(run, comparison, [.. ready.Select(screen => screen.Id)], cancellationToken);
        artifacts.Register(run.Id, null, "cross-screen", key, comparison);

        run.Complete(JsonSerializer.Serialize(comparison.SharedPatterns, AnalysisJson.Options), NowUtc);
        project.TransitionTo(ProjectStatus.AnalysisReady, NowUtc);
        database.OutboxMessages.Add(new OutboxMessage
        {
            Type = "DesignAnalysisCompleted",
            OccurredAtUtc = NowUtc,
            CorrelationId = job.CorrelationId,
            ProjectId = project.Id,
            JobId = job.Id,
            PayloadJson = JsonSerializer.Serialize(
                new { runId = run.Id, screenCount = screens.Count, readyCount = ready.Count },
                JsonSerializerOptions.Web),
        });
    }

    public async Task OnAbandonedAsync(PlatformJob job, CancellationToken cancellationToken)
    {
        var run = await database.AnalysisRuns.FirstAsync(candidate => candidate.Id == job.SubjectId, cancellationToken);
        if (run.Status != AnalysisRunStatus.Running)
        {
            return;
        }

        var cancelled = job.Status == JobStatus.Cancelled;
        if (cancelled)
        {
            run.Cancel(NowUtc);
        }
        else
        {
            run.Fail(job.FailureSummary ?? "The analysis could not be completed.", NowUtc);
        }

        var project = await database.Projects.FirstAsync(candidate => candidate.Id == run.ProjectId, cancellationToken);
        if (project.Status == ProjectStatus.Processing)
        {
            project.TransitionTo(cancelled ? ProjectStatus.Cancelled : ProjectStatus.Failed, NowUtc);
        }
    }

    private async Task SaveComparisonAsync(
        DesignAnalysisRun run,
        CrossScreenAnalysis comparison,
        HashSet<Guid> screenIds,
        CancellationToken cancellationToken)
    {
        var elements = await database.DesignElements
            .Where(element => screenIds.Contains(element.ScreenId))
            .Select(element => new { element.Id, element.ScreenId, element.Key })
            .ToDictionaryAsync(element => (element.ScreenId, element.Key), element => element.Id, cancellationToken);
        var isValid = comparison.SchemaVersion == AnalysisRules.SchemaVersion
            && comparison.Tokens.Count <= 100
            && comparison.Tokens.All(token =>
                token.Name.Length is > 0 and <= 60 && AnalysisRules.IsValidTokenValue(token.Category, token.Value))
            && comparison.SharedPatterns.All(pattern => pattern.ScreenIds.All(screenIds.Contains))
            && comparison.Navigation.All(link =>
                link.Reason.Length <= 300
                && screenIds.Contains(link.ToScreenId)
                && elements.ContainsKey((link.FromScreenId, link.ElementKey)));
        if (!isValid)
        {
            throw new PermanentJobException("invalid_analysis", "The screen comparison was not valid.");
        }

        database.DesignTokens.AddRange(comparison.Tokens.Select(token =>
            DesignToken.Create(run.Id, token.Category, token.Name, token.Value, token.UsageCount)));
        database.ScreenLinks.AddRange(comparison.Navigation.Select(link => ScreenLink.Create(
            run.Id,
            link.FromScreenId,
            elements[(link.FromScreenId, link.ElementKey)],
            link.ToScreenId,
            link.Reason)));
    }
}
