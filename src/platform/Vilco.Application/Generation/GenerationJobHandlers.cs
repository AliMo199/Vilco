using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Analysis;
using Vilco.Application.Blueprints;
using Vilco.Application.Common;
using Vilco.Application.Jobs;
using Vilco.Application.Usage;
using Vilco.Domain.Blueprints;
using Vilco.Domain.Generation;
using Vilco.Domain.Jobs;
using Vilco.Domain.Operations;
using Vilco.Domain.Projects;

namespace Vilco.Application.Generation;

/// <summary>What the stages share: loading, starting the next stage, and stopping the project on failure.</summary>
public abstract class GenerationStageHandler(IVilcoDbContext database, TimeProvider clock) : IJobHandler
{
    public abstract string JobType { get; }

    public virtual TimeSpan Timeout => TimeSpan.FromMinutes(2);

    protected IVilcoDbContext Database => database;

    protected DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public async Task ExecuteAsync(PlatformJob job, CancellationToken cancellationToken)
    {
        var generation = await FindAsync(job, cancellationToken);
        if (generation.Status == GenerationStatus.Running)
        {
            var project = await FindProjectAsync(generation, cancellationToken);
            await RunAsync(job, generation, project, cancellationToken);
        }
    }

    public async Task OnAbandonedAsync(PlatformJob job, CancellationToken cancellationToken)
    {
        var generation = await FindAsync(job, cancellationToken);
        if (generation.Status != GenerationStatus.Running)
        {
            return;
        }

        var cancelled = job.Status == JobStatus.Cancelled;
        if (cancelled)
        {
            generation.Cancel(NowUtc);
        }
        else
        {
            generation.Fail(job.FailureSummary ?? "The project could not be generated.", NowUtc);
        }

        var project = await FindProjectAsync(generation, cancellationToken);
        if (ProjectStatusTransitions.IsActive(project.Status))
        {
            Stop(generation, project, cancelled ? ProjectStatus.Cancelled : ProjectStatus.Failed);
        }
    }

    protected abstract Task RunAsync(
        PlatformJob job,
        ProjectGeneration generation,
        Project project,
        CancellationToken cancellationToken);

    /// <summary>A repair that stops leaves the version before it ready to download.</summary>
    protected void Stop(ProjectGeneration generation, Project project, ProjectStatus status) =>
        project.TransitionTo(generation.RepairOfId is null ? status : ProjectStatus.ExportReady, NowUtc);

    protected static string Key(ProjectGeneration generation, Project project, string name) =>
        $"org/{project.OrganizationId:N}/project/{project.Id:N}/generation/{generation.Id:N}/{name}";

    protected void Continue(PlatformJob job, string nextType) => database.Jobs.Add(PlatformJob.Create(
        job.ProjectId,
        nextType,
        job.SubjectId,
        $"{nextType}:{job.SubjectId:N}",
        job.CorrelationId,
        NowUtc));

    protected void Publish(PlatformJob job, string type, object payload) => database.OutboxMessages.Add(new OutboxMessage
    {
        Type = type,
        OccurredAtUtc = NowUtc,
        CorrelationId = job.CorrelationId,
        ProjectId = job.ProjectId,
        JobId = job.Id,
        PayloadJson = JsonSerializer.Serialize(payload, JsonSerializerOptions.Web),
    });

    protected Task<BlueprintVersion> FindVersionAsync(ProjectGeneration generation, CancellationToken cancellationToken) =>
        database.BlueprintVersions.AsNoTracking()
            .FirstAsync(version => version.Id == generation.BlueprintVersionId, cancellationToken);

    private Task<ProjectGeneration> FindAsync(PlatformJob job, CancellationToken cancellationToken) =>
        database.Generations.FirstAsync(generation => generation.Id == job.SubjectId, cancellationToken);

    private Task<Project> FindProjectAsync(ProjectGeneration generation, CancellationToken cancellationToken) =>
        database.Projects.FirstAsync(project => project.Id == generation.ProjectId, cancellationToken);
}

public sealed class WriteFilesHandler(
    IVilcoDbContext database,
    IObjectStorage storage,
    BlueprintReader blueprints,
    IGenerationEngine engine,
    TimeProvider clock) : GenerationStageHandler(database, clock)
{
    public override string JobType => JobTypes.WriteFiles;

    protected override async Task RunAsync(
        PlatformJob job,
        ProjectGeneration generation,
        Project project,
        CancellationToken cancellationToken)
    {
        var document = await blueprints.ReadAsync(await FindVersionAsync(generation, cancellationToken), cancellationToken);
        var output = await engine.GenerateAsync(
            document,
            VisualRepair.Read(generation.AppliedShiftsJson),
            cancellationToken);
        if (!GeneratedFileRules.AreSafe(output.Files))
        {
            throw new PermanentJobException("unsafe_files", "The generator produced files that are not allowed.");
        }

        if (GeneratedFileRules.FindSecrets(output.Files) is { Count: > 0 } suspicious)
        {
            throw new PermanentJobException(
                "secret_found",
                $"Text from your design looks like a password or key, in {suspicious[0]}. Remove it from the review, then "
                + "build and approve the blueprint again.");
        }

        Database.GenerationChecks.Add(new GenerationCheck
        {
            GenerationId = generation.Id,
            Position = 0,
            Name = "secrets",
            Status = CheckStatus.Passed,
            DurationMs = 0,
            Log = string.Empty,
        });
        var key = Key(generation, project, "source.json");
        await storage.PutAsync(
            key,
            new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(output, AnalysisJson.Options)),
            "application/json",
            cancellationToken);
        generation.SetSource(output.AdapterId, output.AdapterVersion, output.Files.Count, key);
        project.TransitionTo(ProjectStatus.Building, NowUtc);
        Continue(job, JobTypes.BuildProject);
        Publish(job, "BuildRequested", new { generationId = generation.Id, output.AdapterId, output.AdapterVersion });
    }
}

public sealed class BuildProjectHandler(
    IVilcoDbContext database,
    IObjectStorage storage,
    IExecutionService execution,
    IDesignProcessor processor,
    BlueprintReader blueprints,
    UsageService usage,
    TimeProvider clock) : GenerationStageHandler(database, clock)
{
    private static readonly Dictionary<string, CheckStatus> Statuses = new(StringComparer.Ordinal)
    {
        ["not_run"] = CheckStatus.NotRun,
        ["passed"] = CheckStatus.Passed,
        ["failed"] = CheckStatus.Failed,
        ["warning"] = CheckStatus.Warning,
        ["blocked"] = CheckStatus.Blocked,
    };

    public override string JobType => JobTypes.BuildProject;

    public override TimeSpan Timeout => TimeSpan.FromMinutes(15);

    protected override async Task RunAsync(
        PlatformJob job,
        ProjectGeneration generation,
        Project project,
        CancellationToken cancellationToken)
    {
        var source = await GenerationSource.ReadAsync(storage, generation, cancellationToken);
        var started = Stopwatch.GetTimestamp();
        var result = await execution.BuildAsync(source, cancellationToken);
        usage.Record(
            project.OrganizationId,
            project.Id,
            generation.Id,
            generation.RequestedByUserId,
            UsageOperations.Build,
            (long)Math.Ceiling(Stopwatch.GetElapsedTime(started).TotalSeconds));
        var checks = result.Checks
            .Select((check, index) => new GenerationCheck
            {
                GenerationId = generation.Id,
                Position = index + 1,
                Name = check.Name.Length > 40 ? check.Name[..40] : check.Name,
                Status = Statuses.GetValueOrDefault(check.Status, CheckStatus.Failed),
                DurationMs = check.DurationMs,
                Log = check.Log.Length > 40_000 ? check.Log[..40_000] : check.Log,
            })
            .ToList();
        Database.GenerationChecks.AddRange(checks);

        // A finished build must report every expected check. A missing one never counts as passed.
        var isComplete = result.FailureCode is null
            && source.ExpectedChecks.Count > 0
            && source.ExpectedChecks.All(name => checks.Any(check => check.Name == name && check.Status == CheckStatus.Passed))
            && checks.All(check => check.Status != CheckStatus.Failed);
        Publish(job, "BuildCompleted", new { generationId = generation.Id, succeeded = isComplete });
        if (!isComplete)
        {
            var failed = checks.Where(check => check.Status == CheckStatus.Failed).Select(check => check.Name);
            generation.Fail(
                result.FailureMessage ?? $"Not every check passed. Failed: {string.Join(", ", failed.DefaultIfEmpty("none reported"))}.",
                NowUtc);
            Stop(generation, project, ProjectStatus.Failed);
            return;
        }

        var finished = GeneratedFileRules.AddArtifacts(source, result.Artifacts)
            ?? throw new PermanentJobException("unexpected_files", "The build returned files that are not allowed.");
        var key = Key(generation, project, "source-built.json");
        await storage.PutAsync(
            key,
            new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(finished, AnalysisJson.Options)),
            "application/json",
            cancellationToken);
        generation.SetBuiltSource(finished.Files.Count, key);
        await SaveCapturesAsync(generation, project, source, result.Captures, cancellationToken);
        project.TransitionTo(ProjectStatus.Testing, NowUtc);
        Continue(job, JobTypes.InspectProject);
    }

    private async Task SaveCapturesAsync(
        ProjectGeneration generation,
        Project project,
        GeneratedProject source,
        IReadOnlyList<CaptureData> captures,
        CancellationToken cancellationToken)
    {
        var document = await blueprints.ReadAsync(await FindVersionAsync(generation, cancellationToken), cancellationToken);
        for (var position = 0; position < source.Pages.Count; position++)
        {
            var page = source.Pages[position];
            var capture = captures.FirstOrDefault(candidate => candidate.ScreenId == page.ScreenId);
            if (capture is null)
            {
                continue;
            }

            // Pictures come out of the sandbox, so they get the same treatment as uploads.
            NormalizedImage image;
            try
            {
                image = await processor.NormalizeAsync(new MemoryStream(capture.Png), cancellationToken);
            }
            catch (UndecodableImageException)
            {
                continue;
            }

            var key = Key(generation, project, $"captures/{position}.png");
            await storage.PutAsync(key, new MemoryStream(image.NormalizedPng), "image/png", cancellationToken);
            var assetId = document.Screens.FirstOrDefault(screen => screen.Id == page.ScreenId)?.SourceIds.FirstOrDefault();
            Database.GenerationCaptures.Add(new GenerationCapture
            {
                GenerationId = generation.Id,
                Position = position,
                ScreenName = page.Name,
                AssetId = Guid.TryParse(assetId, out var parsed) ? parsed : null,
                StorageKey = key,
                Width = image.Width,
                Height = image.Height,
            });
        }
    }
}

public sealed class PackageProjectHandler(
    IVilcoDbContext database,
    IObjectStorage storage,
    BlueprintReader blueprints,
    TimeProvider clock) : GenerationStageHandler(database, clock)
{
    public override string JobType => JobTypes.PackageProject;

    protected override async Task RunAsync(
        PlatformJob job,
        ProjectGeneration generation,
        Project project,
        CancellationToken cancellationToken)
    {
        var version = await FindVersionAsync(generation, cancellationToken);
        var document = await blueprints.ReadAsync(version, cancellationToken);
        var source = await GenerationSource.ReadAsync(storage, generation, cancellationToken);
        var checks = await Database.GenerationChecks.AsNoTracking()
            .Where(check => check.GenerationId == generation.Id)
            .ToListAsync(cancellationToken);
        var screens = await QualityReports.ReadScreensAsync(Database, generation.Id, cancellationToken);
        var report = QualityReports.Create(generation, document, version.ContentHash, checks, screens, NowUtc);
        var archive = ProjectArchive.Create(source, document, version.ContentHash, report);
        var key = Key(generation, project, "project.zip");
        await storage.PutAsync(key, new MemoryStream(archive), "application/zip", cancellationToken);
        generation.Complete(key, ProjectArchive.Hash(archive), archive.Length, NowUtc);
        project.TransitionTo(ProjectStatus.ExportReady, NowUtc);
        Publish(job, "ExportCompleted", new { generationId = generation.Id, generation.ArchiveSha256 });
    }
}

public static class GenerationSource
{
    public static async Task<GeneratedProject> ReadAsync(
        IObjectStorage storage,
        ProjectGeneration generation,
        CancellationToken cancellationToken)
    {
        await using var content = await storage.OpenReadAsync(generation.SourceKey!, cancellationToken)
            ?? throw new PermanentJobException("source_missing", "The generated files are missing.");
        return (await JsonSerializer.DeserializeAsync<GeneratedProject>(content, AnalysisJson.Options, cancellationToken))!;
    }
}
