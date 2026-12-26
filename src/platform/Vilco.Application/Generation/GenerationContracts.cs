using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vilco.Application.Blueprints;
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
    Task<GeneratedProject> GenerateAsync(BlueprintDocument document, CancellationToken cancellationToken);
}

/// <summary>Runs generated code in a sandbox elsewhere. The API process never runs it.</summary>
public interface IExecutionService
{
    Task<BuildResult> BuildAsync(GeneratedProject project, CancellationToken cancellationToken);
}

public sealed record ReportCheck(string Name, string Status, int DurationMs, string Detail);

public sealed record QualityReport(
    string SchemaVersion,
    string GeneratedAtUtc,
    string Adapter,
    int BlueprintVersion,
    string BlueprintHash,
    string Environment,
    IReadOnlyList<ReportCheck> Checks,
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
    public static QualityReport Create(
        ProjectGeneration generation,
        BlueprintDocument document,
        string blueprintHash,
        IReadOnlyList<GenerationCheck> checks,
        DateTime nowUtc)
    {
        List<ReportCheck> results =
        [
            .. checks.OrderBy(check => check.Position).Select(check => new ReportCheck(
                check.Name,
                BlueprintJson.Name(check.Status),
                check.DurationMs,
                check.Log)),
            new("visual_comparison", "not_run", 0, "Pictures were taken but not compared with the design automatically."),
            new("dependency_scan", "not_run", 0, "The sandbox has no network. Run npm audit and dotnet list package --vulnerable before you use the project."),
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
            "1.0",
            nowUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            $"{generation.AdapterId} {generation.AdapterVersion}",
            document.Version,
            blueprintHash,
            scope == "ui"
                ? "Container without network access, Node.js 26, Chromium"
                : "Container without network access, .NET 11, SQL Server 2025 Express, Node.js 26, Chromium",
            results,
            limitations);
    }
}
