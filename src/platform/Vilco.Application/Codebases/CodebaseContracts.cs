using Vilco.Application.Ai;
using Vilco.Application.Analysis;

namespace Vilco.Application.Codebases;

public sealed record EditorFile(string Path, string Content);

/// <summary>Content is null when the model must not see it.</summary>
public sealed record LockedFile(string Path, string Reason, string? Content);

public sealed record CodeChangeOrder(
    AiConnectionData Connection,
    int ContextTokens,
    string Request,
    IReadOnlyList<EditorFile> Files,
    IReadOnlyList<LockedFile> Locked,
    IReadOnlyList<string> Protected,
    string? Feedback,
    IReadOnlyList<string> ChangedPaths);

public sealed record EditorChange(string Path, string Kind, string? Content);

public sealed record CodeChangeAnswer(
    string Summary,
    IReadOnlyList<EditorChange> Changes,
    string? Problem,
    string? FailureCode,
    bool Retryable,
    IReadOnlyList<ModelExecutionData> Executions);

/// <summary>Asks the AI service of the organization to change code.</summary>
public interface ICodeEditor
{
    Task<CodeChangeAnswer> ChangeAsync(CodeChangeOrder order, CancellationToken cancellationToken);
}

public sealed record CheckFile(string Path, string Content, bool IsBase64);

public sealed record CodeCheck(string Directory, string Name, string Status, int DurationMs, string Log);

public sealed record CodeCheckResult(IReadOnlyList<CodeCheck> Checks, string? FailureCode, string? FailureMessage);

/// <summary>Runs the checks of a project in the sandbox.</summary>
public interface ICodeChecker
{
    Task<CodeCheckResult> CheckAsync(
        IReadOnlyList<CheckFile> files,
        IReadOnlyList<string> directories,
        CancellationToken cancellationToken);
}

/// <summary>Compares the checks before and after a change.</summary>
public static class CheckComparison
{
    /// <summary>Checks that passed before and do not pass any more.</summary>
    public static IReadOnlyList<CodeCheck> FindRegressions(CodeCheckResult? before, CodeCheckResult after) =>
    [
        .. (before?.Checks ?? []).Where(check => check.Status == "passed")
            .Select(check => after.Checks.FirstOrDefault(other => other.Name == check.Name && other.Directory == check.Directory)
                ?? check with { Status = "not_run", Log = after.FailureMessage ?? "This check did not run." })
            .Where(check => check.Status != "passed"),
    ];

    /// <summary>Null when there was nothing to compare.</summary>
    public static bool? IsWorse(CodeCheckResult? before, CodeCheckResult after) =>
        before is null || before.Checks.All(check => check.Status != "passed")
            ? null
            : FindRegressions(before, after).Count > 0;

    public static string Describe(IReadOnlyList<CodeCheck> regressions)
    {
        const int maxLog = 8000;
        return string.Join("\n\n", regressions.Select(check =>
        {
            var place = check.Directory.Length > 0 ? $" in {check.Directory}" : string.Empty;
            return $"{check.Name}{place} fails:\n{(check.Log.Length > maxLog ? check.Log[^maxLog..] : check.Log)}";
        }));
    }
}
