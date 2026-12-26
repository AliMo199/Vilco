using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Ai;
using Vilco.Application.Analysis;
using Vilco.Application.Common;
using Vilco.Application.Generation;
using Vilco.Application.Jobs;
using Vilco.Application.Usage;
using Vilco.Domain.Analysis;
using Vilco.Domain.Codebases;
using Vilco.Domain.Jobs;
using Vilco.Domain.Operations;
using Vilco.Domain.Projects;

namespace Vilco.Application.Codebases;

/// <summary>Files, checks and project state that every step needs.</summary>
public sealed class CodeWorkspace(
    IVilcoDbContext database,
    IObjectStorage storage,
    ICodeChecker checker,
    UsageService usage,
    CodeLimits limits,
    TimeProvider clock)
{
    public CodeLimits Limits => limits;

    public DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public static string Key(Project project, string kind, Guid id, string name) =>
        $"org/{project.OrganizationId:N}/project/{project.Id:N}/{kind}/{id:N}/{name}";

    public async Task<CodeArchive> ReadArchiveAsync(CodeVersion version, CancellationToken cancellationToken) =>
        CodeArchive.Read(await ReadAsync(version.ArchiveKey, cancellationToken), limits);

    public async Task<IReadOnlyList<CodeEdit>> ReadEditsAsync(CodeChange change, CancellationToken cancellationToken) =>
        change.ResultKey is null
            ? []
            : JsonSerializer.Deserialize<List<CodeEdit>>(
                await ReadAsync(change.ResultKey, cancellationToken),
                AnalysisJson.Options)!;

    /// <summary>
    /// Runs the project's own scripts with some edits. Files that can hold secrets stay out. Returns null when nothing
    /// can be run, which the overview explains.
    /// </summary>
    public async Task<CodeCheckResult?> CheckAsync(
        CodeArchive archive,
        CodeOverview overview,
        IReadOnlyList<CodeEdit> edits,
        Project project,
        Guid subjectId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (overview.Directories.Count == 0)
        {
            return null;
        }

        List<CheckFile> files =
        [
            .. archive.ReadTexts(edits).Select(text => new CheckFile(text.Key, text.Value, false)),
            .. archive.Files.Where(file => file is { Kind: CodeFileKind.Data, Bytes: not null })
                .Select(file => new CheckFile(file.Path, Convert.ToBase64String(file.Bytes!), true)),
        ];
        if (files.Sum(file => (long)file.Content.Length) > limits.MaxCheckBytes)
        {
            return new CodeCheckResult([], "too_large", "The project is too large to run its checks here.");
        }

        var started = Stopwatch.GetTimestamp();
        var result = await checker.CheckAsync(files, overview.Directories, cancellationToken);
        usage.Record(
            project.OrganizationId,
            project.Id,
            subjectId,
            userId,
            UsageOperations.Build,
            (long)Math.Ceiling(Stopwatch.GetElapsedTime(started).TotalSeconds));
        return result with
        {
            Checks = [.. result.Checks.Select(check => check.Log.Length > 40_000 ? check with { Log = check.Log[^40_000..] } : check)],
        };
    }

    public async Task<string> SaveAsync(string key, byte[] content, string mediaType, CancellationToken cancellationToken)
    {
        await storage.PutAsync(key, new MemoryStream(content), mediaType, cancellationToken);
        return key;
    }

    /// <summary>The project is ready again as long as it has one version that was read.</summary>
    public async Task ReleaseAsync(Project project, bool hasReadyVersion, CancellationToken cancellationToken)
    {
        if (project.Status != ProjectStatus.Processing)
        {
            return;
        }

        hasReadyVersion = hasReadyVersion || await database.CodeVersions.AnyAsync(
            version => version.ProjectId == project.Id && version.Status == CodeVersionStatus.Ready,
            cancellationToken);
        project.TransitionTo(hasReadyVersion ? ProjectStatus.AnalysisReady : ProjectStatus.Failed, NowUtc);
    }

    private async Task<byte[]> ReadAsync(string key, CancellationToken cancellationToken)
    {
        await using var content = await storage.OpenReadAsync(key, cancellationToken)
            ?? throw new PermanentJobException("code_missing", "The stored code is missing.");
        var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }
}

/// <summary>Reads an uploaded archive and runs its checks once, so that later changes have something to be compared with.</summary>
public sealed class ImportCodeHandler(IVilcoDbContext database, CodeWorkspace workspace) : IJobHandler
{
    public string JobType => JobTypes.ImportCode;

    public TimeSpan Timeout => TimeSpan.FromMinutes(15);

    public async Task ExecuteAsync(PlatformJob job, CancellationToken cancellationToken)
    {
        var version = await FindAsync(job, cancellationToken);
        if (version.Status != CodeVersionStatus.Checking)
        {
            return;
        }

        var project = await database.Projects.FirstAsync(candidate => candidate.Id == version.ProjectId, cancellationToken);
        CodeArchive archive;
        try
        {
            archive = await workspace.ReadArchiveAsync(version, cancellationToken);
        }
        catch (CodeRejectedException rejected)
        {
            throw new PermanentJobException("code_rejected", rejected.Message);
        }

        var overview = CodeOverview.Create(archive);
        var checks = await workspace.CheckAsync(
            archive,
            overview,
            [],
            project,
            version.Id,
            version.CreatedByUserId,
            cancellationToken);
        version.MarkReady(
            JsonSerializer.Serialize(overview, AnalysisJson.Options),
            checks is null ? null : JsonSerializer.Serialize(checks, AnalysisJson.Options));
        await workspace.ReleaseAsync(project, hasReadyVersion: true, cancellationToken);
    }

    public async Task OnAbandonedAsync(PlatformJob job, CancellationToken cancellationToken)
    {
        var version = await FindAsync(job, cancellationToken);
        if (version.Status != CodeVersionStatus.Checking)
        {
            return;
        }

        version.Reject(job.Status == JobStatus.Cancelled
            ? "The import was cancelled."
            : job.FailureSummary ?? "The archive could not be read.");
        var project = await database.Projects.FirstAsync(candidate => candidate.Id == version.ProjectId, cancellationToken);
        await workspace.ReleaseAsync(project, hasReadyVersion: false, cancellationToken);
    }

    private Task<CodeVersion> FindAsync(PlatformJob job, CancellationToken cancellationToken) =>
        database.CodeVersions.FirstAsync(version => version.Id == job.SubjectId, cancellationToken);
}

/// <summary>What writing and checking a change share.</summary>
public abstract class CodeChangeStageHandler(IVilcoDbContext database, CodeWorkspace workspace) : IJobHandler
{
    public abstract string JobType { get; }

    public TimeSpan Timeout => TimeSpan.FromMinutes(15);

    protected IVilcoDbContext Database => database;

    protected CodeWorkspace Workspace => workspace;

    public async Task ExecuteAsync(PlatformJob job, CancellationToken cancellationToken)
    {
        var change = await FindAsync(job, cancellationToken);
        if (change.Status == CodeChangeStatus.Running)
        {
            var version = await database.CodeVersions.AsNoTracking()
                .FirstAsync(candidate => candidate.Id == change.BaseVersionId, cancellationToken);
            await RunAsync(job, change, version, await FindProjectAsync(change, cancellationToken), cancellationToken);
        }
    }

    public async Task OnAbandonedAsync(PlatformJob job, CancellationToken cancellationToken)
    {
        var change = await FindAsync(job, cancellationToken);
        if (change.Status != CodeChangeStatus.Running)
        {
            return;
        }

        if (job.Status == JobStatus.Cancelled)
        {
            change.Cancel(workspace.NowUtc);
        }
        else
        {
            change.Fail(job.FailureSummary ?? "The change could not be made.", workspace.NowUtc);
        }

        await workspace.ReleaseAsync(await FindProjectAsync(change, cancellationToken), hasReadyVersion: true, cancellationToken);
    }

    protected abstract Task RunAsync(
        PlatformJob job,
        CodeChange change,
        CodeVersion version,
        Project project,
        CancellationToken cancellationToken);

    /// <summary>Writes the patch and hands the change over to a person.</summary>
    protected async Task ProposeAsync(
        CodeChange change,
        Project project,
        CodeArchive archive,
        IReadOnlyList<CodeEdit> edits,
        string checksJson,
        bool? madeChecksWorse,
        CancellationToken cancellationToken)
    {
        var original = archive.ReadTexts([]);
        var patch = string.Concat(edits.Select(edit =>
            LineDiff.WritePatch(edit.Path, original.GetValueOrDefault(edit.Path), edit.Text)));
        var patchKey = await workspace.SaveAsync(
            CodeWorkspace.Key(project, "change", change.Id, "change.patch"),
            System.Text.Encoding.UTF8.GetBytes(patch),
            "text/x-patch",
            cancellationToken);
        change.Propose(patchKey, checksJson, madeChecksWorse, workspace.NowUtc);
        await workspace.ReleaseAsync(project, hasReadyVersion: true, cancellationToken);
    }

    /// <summary>The attempt is part of the key, because writing and checking can take turns.</summary>
    public static PlatformJob CreateJob(string type, CodeChange change, string correlationId, DateTime nowUtc) =>
        PlatformJob.Create(
            change.ProjectId,
            type,
            change.Id,
            $"{type}:{change.Id:N}:{change.Attempt}",
            correlationId,
            nowUtc);

    private Task<CodeChange> FindAsync(PlatformJob job, CancellationToken cancellationToken) =>
        database.CodeChanges.FirstAsync(change => change.Id == job.SubjectId, cancellationToken);

    private Task<Project> FindProjectAsync(CodeChange change, CancellationToken cancellationToken) =>
        database.Projects.FirstAsync(project => project.Id == change.ProjectId, cancellationToken);
}

public sealed class WriteCodeHandler(
    IVilcoDbContext database,
    CodeWorkspace workspace,
    ICodeEditor editor,
    AiConnectionService connections,
    UsageService usage,
    IModelExecutionLog executionLog) : CodeChangeStageHandler(database, workspace)
{
    public override string JobType => JobTypes.WriteCode;

    protected override async Task RunAsync(
        PlatformJob job,
        CodeChange change,
        CodeVersion version,
        Project project,
        CancellationToken cancellationToken)
    {
        var connection = await Database.AiConnections.AsNoTracking().FirstOrDefaultAsync(
            candidate => candidate.OrganizationId == project.OrganizationId,
            cancellationToken);
        if (connection is null || connection.Revision != change.AiRevision)
        {
            throw new PermanentJobException(
                "ai_connection_changed",
                "The AI service was changed or removed after this change started. Ask for the change again.");
        }

        var data = connections.Open(connection)
            ?? throw new PermanentJobException("ai_key_unreadable", "An admin must enter the API key of the AI service again.");
        await EnsureBudgetAsync(change, project, cancellationToken);

        var archive = await Workspace.ReadArchiveAsync(version, cancellationToken);
        var previous = await Workspace.ReadEditsAsync(change, cancellationToken);
        var answer = await editor.ChangeAsync(
            CreateOrder(change, connection.ContextTokens, data, version, archive, previous),
            cancellationToken);
        await RecordAsync(job, change, answer);
        if (answer is { FailureCode: { } waiting, Retryable: true } && job.AttemptCount < job.MaxAttempts)
        {
            throw new TransientJobException(waiting, Explain(waiting));
        }

        if (previous.Count > 0 && (answer.FailureCode is not null || answer.Problem is not null || answer.Changes.Count == 0))
        {
            // The correction did not work out. The last change is still worth seeing, together with the failed checks.
            await ProposeAsync(change, project, archive, previous, change.ChecksJson!, true, cancellationToken);
            return;
        }

        if (answer.FailureCode is { } code)
        {
            throw new PermanentJobException(code, Explain(code));
        }

        if (answer.Problem is not null || answer.Changes.Count == 0)
        {
            change.Fail($"The model could not make this change: {answer.Problem ?? "it gave no reason."}", Workspace.NowUtc);
            await Workspace.ReleaseAsync(project, hasReadyVersion: true, cancellationToken);
            return;
        }

        var edits = Merge(archive, previous, answer.Changes, change.MayChangeTests);
        var key = await Workspace.SaveAsync(
            CodeWorkspace.Key(project, "change", change.Id, $"edits-{change.Attempt}.json"),
            JsonSerializer.SerializeToUtf8Bytes(edits, AnalysisJson.Options),
            "application/json",
            cancellationToken);
        change.SetResult(key, answer.Summary.Length > 4000 ? answer.Summary[..4000] : answer.Summary);
        Database.Jobs.Add(CreateJob(JobTypes.CheckCode, change, job.CorrelationId, Workspace.NowUtc));
    }

    private async Task EnsureBudgetAsync(CodeChange change, Project project, CancellationToken cancellationToken)
    {
        var spent = await Database.ModelExecutions
            .Where(execution => execution.RunId == change.Id)
            .SumAsync(execution => execution.EstimatedCostUsd, cancellationToken);
        if (spent >= Workspace.Limits.MaxCostPerChangeUsd)
        {
            throw new PermanentJobException("budget_exceeded", "This change reached its cost limit.");
        }

        try
        {
            await usage.EnsureAiBudgetAsync(project.OrganizationId, cancellationToken);
        }
        catch (QuotaExceededException exceeded)
        {
            throw new PermanentJobException("budget_exceeded", exceeded.Message);
        }
    }

    private static CodeChangeOrder CreateOrder(
        CodeChange change,
        int contextTokens,
        AiConnectionData data,
        CodeVersion version,
        CodeArchive archive,
        IReadOnlyList<CodeEdit> previous)
    {
        List<EditorFile> files = [];
        List<LockedFile> locked = [];
        var original = archive.ReadTexts([]);
        foreach (var (path, text) in archive.ReadTexts(previous))
        {
            var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
            if (CodeRules.IsProtected(path))
            {
                // Lock files are long, and the model does not need them.
                var isShort = normalized.Length < 20_000;
                locked.Add(new LockedFile(path, "Vilco does not change this kind of file", isShort ? normalized : null));
            }
            else if (!change.MayChangeTests && CodeRules.IsTest(path) && original.ContainsKey(path))
            {
                locked.Add(new LockedFile(path, "Existing tests may not change", normalized));
            }
            else
            {
                files.Add(new EditorFile(path, normalized));
            }
        }

        locked.AddRange(archive.Files.Where(file => file.Kind == CodeFileKind.Withheld)
            .Select(file => new LockedFile(file.Path, "It can contain passwords", null)));
        locked.AddRange(archive.Files.Where(file => file.Kind == CodeFileKind.Data)
            .Select(file => new LockedFile(file.Path, "It is not a text that Vilco edits", null)));
        var checks = Deserialize(change.ChecksJson);
        var feedback = change.Attempt == 1 || checks is null
            ? null
            : CheckComparison.Describe(CheckComparison.FindRegressions(Deserialize(version.ChecksJson), checks));
        return new CodeChangeOrder(
            data,
            contextTokens,
            change.Request,
            files,
            locked,
            CodeRules.Protected,
            feedback,
            [.. previous.Select(edit => edit.Path)]);
    }

    public static CodeCheckResult? Deserialize(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<CodeCheckResult>(json, AnalysisJson.Options);

    /// <summary>
    /// Adds the answer to earlier edits and checks every rule again. The answer comes from a model, through a service
    /// that only helps it to follow the rules.
    /// </summary>
    public static IReadOnlyList<CodeEdit> Merge(
        CodeArchive archive,
        IReadOnlyList<CodeEdit> previous,
        IReadOnlyList<EditorChange> changes,
        bool mayChangeTests)
    {
        var original = archive.ReadTexts([]);
        var edits = previous.ToDictionary(edit => edit.Path, StringComparer.Ordinal);
        var known = archive.Files.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var change in changes)
        {
            var isKnown = known.TryGetValue(change.Path, out var file);
            if (!CodeRules.IsSafePath(change.Path)
                || CodeRules.IsIgnored(change.Path)
                || CodeRules.IsProtected(change.Path)
                || CodeRules.HasSecretName(change.Path)
                || (isKnown && (file!.Kind != CodeFileKind.Text || file.Path != change.Path))
                || (isKnown && !mayChangeTests && CodeRules.IsTest(change.Path)))
            {
                throw new PermanentJobException("change_not_allowed", $"The model tried to change a file that is off limits: {change.Path}");
            }

            if (change.Content is not null && CodeRules.HasSecret(change.Path, change.Content))
            {
                throw new PermanentJobException("secret_found", $"The model wrote something that looks like a password or key into {change.Path}.");
            }

            var text = change.Content is null || !original.TryGetValue(change.Path, out var before)
                ? change.Content
                : CodeArchive.RestoreLineEndings(before, change.Content);
            edits[change.Path] = new CodeEdit(change.Path, text);
        }

        List<CodeEdit> result =
        [
            .. edits.Values.Where(edit => edit.Text != original.GetValueOrDefault(edit.Path))
                .OrderBy(edit => edit.Path, StringComparer.Ordinal),
        ];
        return result.Count is > 0 and <= 40
            ? result
            : throw new PermanentJobException("change_not_allowed", "The model changed nothing, or far too many files.");
    }

    private Task RecordAsync(PlatformJob job, CodeChange change, CodeChangeAnswer answer) => executionLog.RecordAsync(
        [.. answer.Executions.Select(execution => new ModelExecution
        {
            ProjectId = change.ProjectId,
            RunId = change.Id,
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
            OccurredAtUtc = Workspace.NowUtc,
        })],
        CancellationToken.None);

    private static string Explain(string code) => code switch
    {
        "ai_unavailable" => "The AI service is not responding.",
        "ai_rejected" => "The AI service rejected the request. Test the connection in the settings of the organization.",
        "ai_refused" => "The AI service declined this request.",
        "ai_truncated" => "The change was too long for this model. Ask for a smaller one.",
        _ => "The model did not answer in a usable way. Describe the change differently, or use a larger model.",
    };
}

/// <summary>Runs the checks with the change. If something broke, the model gets another try, at most twice.</summary>
public sealed class CheckCodeHandler(IVilcoDbContext database, CodeWorkspace workspace)
    : CodeChangeStageHandler(database, workspace)
{
    public override string JobType => JobTypes.CheckCode;

    protected override async Task RunAsync(
        PlatformJob job,
        CodeChange change,
        CodeVersion version,
        Project project,
        CancellationToken cancellationToken)
    {
        var archive = await Workspace.ReadArchiveAsync(version, cancellationToken);
        var edits = await Workspace.ReadEditsAsync(change, cancellationToken);
        var overview = JsonSerializer.Deserialize<CodeOverview>(version.OverviewJson!, AnalysisJson.Options)!;
        var before = WriteCodeHandler.Deserialize(version.ChecksJson);
        var after = await Workspace.CheckAsync(
            archive,
            overview,
            edits,
            project,
            change.Id,
            change.RequestedByUserId,
            cancellationToken)
            ?? new CodeCheckResult([], null, null);
        var checksJson = JsonSerializer.Serialize(after, AnalysisJson.Options);

        // A sandbox that stopped says nothing about the code, unless the code ran into a limit.
        var isWorse = CheckComparison.IsWorse(before, after);
        if (isWorse == true && change.Attempt < CodeChange.MaxAttempts)
        {
            change.TryAgain(checksJson);
            Database.Jobs.Add(CreateJob(JobTypes.WriteCode, change, job.CorrelationId, Workspace.NowUtc));
            return;
        }

        await ProposeAsync(change, project, archive, edits, checksJson, isWorse, cancellationToken);
    }
}
