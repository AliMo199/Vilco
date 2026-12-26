using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Blueprints;
using Vilco.Application.Common;
using Vilco.Domain.Generation;

namespace Vilco.Application.Generation;

// Mirrors vilco_services/generation/app.py and vilco_services/execution/app.py.
public sealed record GeneratedFile(string Path, string Content);

public sealed record GeneratedPage(string ScreenId, string Name, string Path, int Width, int Height);

public sealed record FlowField(string Name, string Type);

/// <summary>A form that the build fills in with a real browser.</summary>
public sealed record GeneratedFlow(string Page, string Entity, IReadOnlyList<FlowField> Fields, string? ListPath);

public sealed record GeneratedAccounts(string SignIn, string RegisterPage, bool IsBuiltInRegister);

public sealed record GeneratedProject(
    string AdapterId,
    string AdapterVersion,
    IReadOnlyList<GeneratedFile> Files,
    IReadOnlyList<GeneratedPage> Pages,
    IReadOnlyList<GeneratedFlow> Flows,
    GeneratedAccounts? Accounts,
    IReadOnlyList<string> ExpectedChecks);

public sealed record CheckData(string Name, string Status, int DurationMs, string Log);

public sealed record CaptureData(string ScreenId, byte[] Png);

public sealed record BuildResult(
    IReadOnlyList<CheckData> Checks,
    IReadOnlyList<CaptureData> Captures,
    IReadOnlyList<GeneratedFile> Artifacts,
    string? FailureCode,
    string? FailureMessage);

public interface IGenerationEngine
{
    /// <summary>Shifts say how far components must move down, in pixels, after a comparison with the design.</summary>
    Task<GeneratedProject> GenerateAsync(
        BlueprintDocument document,
        IReadOnlyDictionary<string, int> shifts,
        CancellationToken cancellationToken);
}

/// <summary>Runs generated code in a sandbox elsewhere. The API process never runs it.</summary>
public interface IExecutionService
{
    Task<BuildResult> BuildAsync(GeneratedProject project, CancellationToken cancellationToken);
}

public sealed record ReportCheck(string Name, string Status, int DurationMs, string Detail);

public sealed record ReportDifference(string Kind, string Severity, string Element, string Message);

public sealed record ReportScreen(
    string Name,
    double? Similarity,
    double? ChangedPixels,
    int ExpectedElements,
    int FoundElements,
    IReadOnlyList<ReportDifference> Differences);

public sealed record ReportRepair(int Attempt, string Outcome, string Changed);

public sealed record QualityReport(
    string SchemaVersion,
    string GeneratedAtUtc,
    string Adapter,
    int BlueprintVersion,
    string BlueprintHash,
    string Environment,
    IReadOnlyList<ReportCheck> Checks,
    IReadOnlyList<ReportScreen> Screens,
    ReportRepair? Repair,
    IReadOnlyList<string> KnownLimitations);

/// <summary>Checks generated files before they are stored, built or offered for download.</summary>
public static partial class GeneratedFileRules
{
    private const int MaxFiles = 1000;
    private const long MaxTotalCharacters = 20_000_000;

    public static bool AreSafe(IReadOnlyList<GeneratedFile> files) =>
        files.Count is > 0 and <= MaxFiles
        && files.Sum(file => (long)file.Content.Length) <= MaxTotalCharacters
        && files.Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == files.Count
        && files.All(file => file.Path.Length <= 200
            && PathPattern().IsMatch(file.Path)
            && !file.Path.Split('/').Any(part => part is "." or ".." or ".git" or "node_modules"));

    /// <summary>Returns the files that seem to contain a credential, for example from text in a screenshot.</summary>
    public static IReadOnlyList<string> FindSecrets(IReadOnlyList<GeneratedFile> files) =>
        [.. files.Where(file => SecretPattern().IsMatch(file.Content)).Select(file => file.Path)];

    /// <summary>
    /// Adds files that only exist after a build: database migrations and the API description. They come out of the
    /// sandbox, so only these exact places are accepted, and nothing can be replaced.
    /// </summary>
    public static GeneratedProject? AddArtifacts(GeneratedProject project, IReadOnlyList<GeneratedFile> artifacts)
    {
        var hasBackend = project.Files.Any(file => file.Path.StartsWith("backend/", StringComparison.Ordinal));
        var isExpected = artifacts.All(artifact => ArtifactPattern().IsMatch(artifact.Path))
            && (hasBackend
                ? artifacts.Count(artifact => artifact.Path.EndsWith(".cs", StringComparison.Ordinal)) == 3
                    && artifacts.Any(artifact => artifact.Path == "backend/openapi.json")
                : artifacts.Count == 0);
        List<GeneratedFile> files = [.. project.Files, .. artifacts];
        return isExpected && AreSafe(files) && FindSecrets(artifacts).Count == 0
            ? project with { Files = [.. files.OrderBy(file => file.Path, StringComparer.Ordinal)] }
            : null;
    }

    [GeneratedRegex(@"^backend/(openapi\.json|src/App\.Infrastructure/Migrations/[A-Za-z0-9_.]{1,80}\.cs)$")]
    private static partial Regex ArtifactPattern();

    [GeneratedRegex("^[A-Za-z0-9._-]+(/[A-Za-z0-9._-]+)*$")]
    private static partial Regex PathPattern();

    [GeneratedRegex(
        @"-----BEGIN [A-Z ]*PRIVATE KEY-----|\bAKIA[0-9A-Z]{16}\b|\bgh[pousr]_[A-Za-z0-9]{36,}|\bsk-[A-Za-z0-9_-]{24,}|\bxox[abprs]-[A-Za-z0-9-]{20,}|\beyJ[A-Za-z0-9_-]{20,}\.eyJ[A-Za-z0-9_-]{20,}\.")]
    private static partial Regex SecretPattern();
}

public static class ProjectArchive
{
    // A fixed date keeps archives of the same content identical.
    private static readonly DateTimeOffset EntryDate = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static byte[] Create(
        GeneratedProject project,
        BlueprintDocument document,
        string blueprintHash,
        QualityReport report)
    {
        var options = new JsonSerializerOptions(BlueprintJson.Options) { WriteIndented = true };
        List<GeneratedFile> files =
        [
            .. project.Files,
            new("vilco/blueprint.json", JsonSerializer.Serialize(document, options) + "\n"),
            new("vilco/quality-report.json", JsonSerializer.Serialize(report, options) + "\n"),
        ];
        var manifest = new
        {
            SchemaVersion = "1.0",
            project.AdapterId,
            project.AdapterVersion,
            BlueprintVersion = document.Version,
            BlueprintHash = blueprintHash,
            Files = files.Select(file => new
            {
                file.Path,
                Sha256 = Hash(Encoding.UTF8.GetBytes(file.Content)),
                SizeBytes = Encoding.UTF8.GetByteCount(file.Content),
            }),
        };
        files.Add(new("vilco/manifest.json", JsonSerializer.Serialize(manifest, options) + "\n"));

        var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in files)
            {
                var entry = archive.CreateEntry(file.Path, CompressionLevel.Optimal);
                entry.LastWriteTime = EntryDate;
                using var target = entry.Open();
                target.Write(Encoding.UTF8.GetBytes(file.Content));
            }
        }

        var content = buffer.ToArray();
        Verify(content, files);
        return content;
    }

    public static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>Opens the finished archive again and compares every file.</summary>
    private static void Verify(byte[] content, List<GeneratedFile> files)
    {
        using var archive = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
        var expected = files.ToDictionary(file => file.Path, file => file.Content, StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            if (!expected.Remove(entry.FullName, out var original) || reader.ReadToEnd() != original)
            {
                throw new InvalidOperationException($"The archive entry {entry.FullName} is damaged.");
            }
        }

        if (expected.Count > 0)
        {
            throw new InvalidOperationException("The archive is incomplete.");
        }
    }
}

public static class QualityReports
{
    public static async Task<IReadOnlyList<ReportScreen>> ReadScreensAsync(
        IVilcoDbContext database,
        Guid generationId,
        CancellationToken cancellationToken)
    {
        var captures = await database.GenerationCaptures.AsNoTracking()
            .Where(capture => capture.GenerationId == generationId)
            .OrderBy(capture => capture.Position)
            .ToListAsync(cancellationToken);
        var issues = await database.QualityIssues.AsNoTracking()
            .Where(issue => database.GenerationCaptures.Any(
                capture => capture.Id == issue.CaptureId && capture.GenerationId == generationId))
            .OrderBy(issue => issue.Position)
            .ToListAsync(cancellationToken);
        return
        [
            .. captures.Select(capture => new ReportScreen(
                capture.ScreenName,
                capture.Similarity,
                capture.ChangedPixels,
                capture.ExpectedElements,
                capture.FoundElements,
                [
                    .. issues.Where(issue => issue.CaptureId == capture.Id).Select(issue => new ReportDifference(
                        issue.Kind,
                        BlueprintJson.Name(issue.Severity),
                        issue.ElementName,
                        issue.Message)),
                ])),
        ];
    }

    public static QualityReport Create(
        ProjectGeneration generation,
        BlueprintDocument document,
        string blueprintHash,
        IReadOnlyList<GenerationCheck> checks,
        IReadOnlyList<ReportScreen> screens,
        DateTime nowUtc)
    {
        List<ReportCheck> results =
        [
            .. checks.OrderBy(check => check.Position).Select(check => new ReportCheck(
                check.Name,
                BlueprintJson.Name(check.Status),
                check.DurationMs,
                check.Log)),

            // Nothing is left out of the report just because an earlier step stopped.
            .. new[] { InspectProjectHandler.VisualCheck, InspectProjectHandler.DependencyCheck }
                .Where(name => checks.All(check => check.Name != name))
                .Select(name => new ReportCheck(name, "not_run", 0, "This check runs after a build that passes.")),
        ];
        var scope = document.Target.Scope;
        var hasAccounts = document.Api.Operations.Any(operation => operation.Access != "anonymous")
            || document.Interactions.Any(interaction =>
                interaction.TargetId is BlueprintBinding.SignInTarget or BlueprintBinding.RegisterTarget);
        List<string> limitations =
        [
            "Passing these checks does not make the project ready for production. Have a developer review it.",
        ];
        if (scope == "ui")
        {
            limitations.Add("There is no backend. Records are kept in the browser, and signing in does not work.");
        }
        else if (hasAccounts)
        {
            limitations.Add("Accounts work, but email addresses are not confirmed and forgotten passwords cannot be reset yet.");
        }

        if (scope != "backend")
        {
            limitations.Add("Pictures, charts and icons are placeholders.");
        }

        limitations.AddRange(document.Quality.Unresolved.Select(item => item.Note));
        return new QualityReport(
            "1.1",
            nowUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            $"{generation.AdapterId} {generation.AdapterVersion}",
            document.Version,
            blueprintHash,
            scope == "ui"
                ? "Container without network access, Node.js 26, Chromium"
                : "Container without network access, .NET 11, SQL Server 2025 Express, Node.js 26, Chromium",
            results,
            screens,
            generation.RepairOfId is null
                ? null
                : new ReportRepair(
                    generation.RepairAttempt,
                    generation.RepairOutcome is { } outcome ? BlueprintJson.Name(outcome) : "unknown",
                    "Only vertical spacing was corrected. Tests and checks stayed the same."),
            limitations);
    }
}
