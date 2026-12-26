using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Analysis;
using Vilco.Application.Blueprints;
using Vilco.Application.Common;
using Vilco.Application.Jobs;
using Vilco.Domain.Analysis;
using Vilco.Domain.DesignAssets;
using Vilco.Domain.Generation;
using Vilco.Domain.Jobs;
using Vilco.Domain.Projects;

namespace Vilco.Application.Generation;

/// <summary>A public package that a generated project uses. The names come from Vilco's templates.</summary>
public sealed record PackageInfo(string Ecosystem, string Name, string Version, bool IsDevelopmentOnly);

public sealed record PackageAdvisory(PackageInfo Package, string Id, string Severity, string Summary);

/// <summary>Looks packages up in a public vulnerability database. Only names and versions leave the platform.</summary>
public interface IDependencyScanner
{
    /// <summary>Returns null when scanning is turned off.</summary>
    Task<IReadOnlyList<PackageAdvisory>?> ScanAsync(
        IReadOnlyList<PackageInfo> packages,
        CancellationToken cancellationToken);
}

public static class PackageList
{
    /// <summary>Reads the lock files, because they contain every indirect package with its exact version.</summary>
    public static IReadOnlyList<PackageInfo> Read(IReadOnlyList<GeneratedFile> files) =>
    [
        .. files.SelectMany(file => file.Path.Split('/')[^1] switch
        {
            "package-lock.json" => ReadNpm(file.Content),
            "packages.lock.json" => ReadNuGet(file.Content, file.Path.Contains("tests/", StringComparison.Ordinal)),
            _ => [],
        })
        .GroupBy(package => (package.Ecosystem, package.Name, package.Version))
        .Select(group => group.First() with { IsDevelopmentOnly = group.All(package => package.IsDevelopmentOnly) })
        .OrderBy(package => package.Ecosystem, StringComparer.Ordinal)
        .ThenBy(package => package.Name, StringComparer.Ordinal)
        .ThenBy(package => package.Version, StringComparer.Ordinal),
    ];

    private static List<PackageInfo> ReadNpm(string content)
    {
        const string folder = "node_modules/";
        using var document = JsonDocument.Parse(content);
        List<PackageInfo> packages = [];
        foreach (var entry in document.RootElement.GetProperty("packages").EnumerateObject())
        {
            var start = entry.Name.LastIndexOf(folder, StringComparison.Ordinal);
            if (start >= 0 && entry.Value.TryGetProperty("version", out var version))
            {
                var isDevelopmentOnly = entry.Value.TryGetProperty("dev", out var dev) && dev.GetBoolean();
                packages.Add(new("npm", entry.Name[(start + folder.Length)..], version.GetString()!, isDevelopmentOnly));
            }
        }

        return packages;
    }

    private static List<PackageInfo> ReadNuGet(string content, bool isDevelopmentOnly)
    {
        using var document = JsonDocument.Parse(content);
        return
        [
            .. document.RootElement.GetProperty("dependencies").EnumerateObject()
                .SelectMany(framework => framework.Value.EnumerateObject())
                .Where(package => package.Value.TryGetProperty("resolved", out _))
                .Select(package => new PackageInfo(
                    "NuGet",
                    package.Name,
                    package.Value.GetProperty("resolved").GetString()!,
                    isDevelopmentOnly)),
        ];
    }
}

/// <summary>Decides what a repair corrects and whether it helped.</summary>
public static class VisualRepair
{
    // Spacing moves in steps of four pixels, so smaller offsets are as good as it gets.
    private const int NoiseInPixels = 2;
    private const int WorthwhileInPixels = 8;
    private const double MinimumGain = 0.01;
    private const double MaximumLossOnOnePage = 0.05;

    /// <summary>
    /// How far every measured component must move down in total. Returns null when nothing is far enough off.
    /// </summary>
    public static Dictionary<string, int>? ProposeShifts(
        IReadOnlyDictionary<string, int> applied,
        IEnumerable<ElementMeasurement> measurements)
    {
        var shifts = new Dictionary<string, int>(applied, StringComparer.Ordinal);
        var isWorthwhile = false;
        foreach (var measurement in measurements)
        {
            var offset = Math.Abs(measurement.OffsetY) <= NoiseInPixels ? 0 : measurement.OffsetY;
            shifts[measurement.ElementId] = Math.Clamp(applied.GetValueOrDefault(measurement.ElementId) - offset, -4000, 4000);
            isWorthwhile |= Math.Abs(offset) >= WorthwhileInPixels;
        }

        return isWorthwhile ? shifts : null;
    }

    /// <summary>A repair only counts when the pages come closer to the design and nothing else gets worse.</summary>
    public static RepairOutcome Judge(
        IReadOnlyDictionary<int, double> before,
        IReadOnlyDictionary<int, double> after,
        IEnumerable<GenerationCheck> checksBefore,
        IReadOnlyCollection<GenerationCheck> checksAfter)
    {
        var changes = after
            .Where(page => before.ContainsKey(page.Key))
            .Select(page => page.Value - before[page.Key])
            .ToList();
        var isAnotherCheckWorse = checksBefore
            .Where(check => check.Status == CheckStatus.Passed
                && check.Name is not (InspectProjectHandler.VisualCheck or InspectProjectHandler.DependencyCheck))
            .Any(check => checksAfter.All(other => other.Name != check.Name || other.Status != CheckStatus.Passed));
        return changes.Count > 0
            && changes.Average() >= MinimumGain
            && changes.Min() >= -MaximumLossOnOnePage
            && !isAnotherCheckWorse
                ? RepairOutcome.Improved
                : RepairOutcome.NotImproved;
    }

    public static IReadOnlyDictionary<string, int> Read(string? json) =>
        json is null ? new Dictionary<string, int>() : JsonSerializer.Deserialize<Dictionary<string, int>>(json)!;
}

/// <summary>
/// Compares the pages with the design and looks up the packages. Neither can block the download, so when a service is
/// missing the report says that the check did not run.
/// </summary>
public sealed class InspectProjectHandler(
    IVilcoDbContext database,
    IObjectStorage storage,
    IDesignProcessor processor,
    IDependencyScanner scanner,
    BlueprintReader blueprints,
    TimeProvider clock) : GenerationStageHandler(database, clock)
{
    public const string VisualCheck = "visual_comparison";
    public const string DependencyCheck = "dependency_scan";
    private const int MaxElements = 500;

    public override string JobType => JobTypes.InspectProject;

    public override TimeSpan Timeout => TimeSpan.FromMinutes(12);

    protected override async Task RunAsync(
        PlatformJob job,
        ProjectGeneration generation,
        Project project,
        CancellationToken cancellationToken)
    {
        var source = await GenerationSource.ReadAsync(storage, generation, cancellationToken);
        var captures = await Database.GenerationCaptures
            .Where(capture => capture.GenerationId == generation.Id)
            .OrderBy(capture => capture.Position)
            .ToListAsync(cancellationToken);
        var checks = await Database.GenerationChecks
            .Where(check => check.GenerationId == generation.Id)
            .ToListAsync(cancellationToken);
        var nextPosition = checks.Count == 0 ? 1 : checks.Max(check => check.Position) + 1;

        IReadOnlyDictionary<int, PageComparison>? compared;
        try
        {
            compared = await CompareAsync(generation, source, captures, cancellationToken);
        }
        catch (Exception error) when (IsServiceFailure(error, cancellationToken) && job.AttemptCount >= job.MaxAttempts)
        {
            compared = null;
        }

        if (compared is not null)
        {
            await SaveComparisonsAsync(generation, project, captures, compared, cancellationToken);
        }

        Database.GenerationChecks.Add(DescribeComparison(generation, captures, compared, nextPosition));
        Database.GenerationChecks.Add(await ScanAsync(generation, source, nextPosition + 1, cancellationToken));

        var applied = VisualRepair.Read(generation.AppliedShiftsJson);
        var proposed = VisualRepair.ProposeShifts(
            applied,
            compared?.Values.SelectMany(comparison => comparison.Measurements) ?? []);
        var outcome = generation.RepairOfId is { } originalId && compared is { Count: > 0 }
            ? await JudgeAsync(originalId, captures, checks, cancellationToken)
            : (RepairOutcome?)null;
        generation.SetInspection(
            compared is { Count: > 0 } ? Math.Round(compared.Values.Average(comparison => comparison.Similarity), 4) : null,
            proposed is null ? null : JsonSerializer.Serialize(proposed),
            outcome);
        if (outcome is not null)
        {
            Publish(job, "RepairCompleted", new { generationId = generation.Id, outcome = outcome.ToString() });
        }

        Continue(job, JobTypes.PackageProject);
    }

    private static bool IsServiceFailure(Exception error, CancellationToken cancellationToken) =>
        error is HttpRequestException or InvalidDataException or JsonException
        || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    private async Task<Dictionary<int, PageComparison>> CompareAsync(
        ProjectGeneration generation,
        GeneratedProject source,
        List<GenerationCapture> captures,
        CancellationToken cancellationToken)
    {
        var document = await blueprints.ReadAsync(await FindVersionAsync(generation, cancellationToken), cancellationToken);
        var compared = new Dictionary<int, PageComparison>();
        foreach (var capture in captures)
        {
            // The design can be gone by now.
            var designKey = await Database.AssetVariants
                .Where(variant => variant.AssetId == capture.AssetId
                    && variant.Kind == AssetVariantKind.Normalized
                    && Database.DesignAssets.Any(asset => asset.Id == variant.AssetId && asset.DeletedAtUtc == null))
                .Select(variant => variant.StorageKey)
                .FirstOrDefaultAsync(cancellationToken);
            var design = designKey is null ? null : await ReadAsync(designKey, cancellationToken);
            var picture = await ReadAsync(capture.StorageKey, cancellationToken);
            if (design is null || picture is null)
            {
                continue;
            }

            var page = source.Pages[capture.Position];
            ExpectedElement[] elements =
            [
                .. document.Components
                    .Where(component => component.ScreenId == page.ScreenId)
                    .Take(MaxElements)
                    .Select(component => new ExpectedElement(
                        component.Id,
                        component.Type,
                        component.Name,
                        component.Text,
                        component.Bounds)),
            ];
            try
            {
                compared[capture.Position] = await processor.ComparePageAsync(
                    design,
                    picture,
                    page.Width,
                    elements,
                    cancellationToken);
            }
            catch (UndecodableImageException)
            {
                // Reported as not compared.
            }
        }

        return compared;
    }

    private async Task<byte[]?> ReadAsync(string key, CancellationToken cancellationToken)
    {
        await using var content = await storage.OpenReadAsync(key, cancellationToken);
        if (content is null)
        {
            return null;
        }

        var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    private async Task SaveComparisonsAsync(
        ProjectGeneration generation,
        Project project,
        List<GenerationCapture> captures,
        IReadOnlyDictionary<int, PageComparison> compared,
        CancellationToken cancellationToken)
    {
        foreach (var capture in captures.Where(capture => compared.ContainsKey(capture.Position)))
        {
            var comparison = compared[capture.Position];
            var key = Key(generation, project, $"captures/{capture.Position}-difference.png");
            await storage.PutAsync(key, new MemoryStream(comparison.DifferencePng), "image/png", cancellationToken);
            capture.SetComparison(
                comparison.Similarity,
                comparison.ChangedPixels,
                comparison.ExpectedCount,
                comparison.FoundCount,
                key);
            Database.QualityIssues.AddRange(comparison.Differences.Select((difference, index) => new QualityIssue
            {
                CaptureId = capture.Id,
                Position = index,
                Kind = Shorten(difference.Kind, 20),
                Severity = ReadSeverity(difference.Severity),
                ElementName = Shorten(difference.ElementName, DesignElement.NameMaxLength),
                Message = Shorten(difference.Message, 200),
            }));
        }
    }

    private static QualitySeverity ReadSeverity(string severity) => severity switch
    {
        "low" => QualitySeverity.Low,
        "medium" => QualitySeverity.Medium,
        _ => QualitySeverity.High,
    };

    private static string Shorten(string text, int length) => text.Length > length ? text[..length] : text;

    private static GenerationCheck DescribeComparison(
        ProjectGeneration generation,
        List<GenerationCapture> captures,
        IReadOnlyDictionary<int, PageComparison>? compared,
        int position)
    {
        var (status, log) = compared switch
        {
            _ when captures.Count == 0 => (CheckStatus.NotRun, "There are no pictures of pages to compare."),
            null => (CheckStatus.NotRun, "The comparison service was not available."),
            { Count: 0 } => (CheckStatus.NotRun, "The design files are no longer available."),
            _ => (
                compared.Count == captures.Count
                    && compared.Values.All(comparison => comparison.Differences.Count == 0)
                        ? CheckStatus.Passed
                        : CheckStatus.Warning,
                string.Join('\n', captures.Select(capture => compared.TryGetValue(capture.Position, out var comparison)
                    ? $"{capture.ScreenName}: {comparison.FoundCount} of {comparison.ExpectedCount} elements found, "
                        + $"{comparison.Differences.Count} differences, similarity {Percent(comparison.Similarity)}."
                    : $"{capture.ScreenName}: not compared, because its design is not available."))),
        };
        return new GenerationCheck
        {
            GenerationId = generation.Id,
            Position = position,
            Name = VisualCheck,
            Status = status,
            DurationMs = 0,
            Log = log,
        };
    }

    private static string Percent(double value) =>
        Math.Round(value * 100).ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";

    private async Task<GenerationCheck> ScanAsync(
        ProjectGeneration generation,
        GeneratedProject source,
        int position,
        CancellationToken cancellationToken)
    {
        var packages = PackageList.Read(source.Files);
        CheckStatus status;
        string log;
        try
        {
            var advisories = packages.Count == 0 ? [] : await scanner.ScanAsync(packages, cancellationToken);
            (status, log) = advisories switch
            {
                null => (CheckStatus.NotRun, "Looking up packages is turned off. " + ScanYourself),
                { Count: 0 } => (
                    CheckStatus.Passed,
                    $"No known problems in {packages.Count} packages, according to OSV.dev. New problems are found every day, "
                    + "so check again before you publish."),
                _ => (CheckStatus.Warning, string.Join('\n', advisories.Select(Describe))),
            };
        }
        catch (Exception error) when (IsServiceFailure(error, cancellationToken))
        {
            (status, log) = (CheckStatus.NotRun, "The vulnerability database could not be reached. " + ScanYourself);
        }

        return new GenerationCheck
        {
            GenerationId = generation.Id,
            Position = position,
            Name = DependencyCheck,
            Status = status,
            DurationMs = 0,
            Log = Shorten(log, 40_000),
        };
    }

    private const string ScanYourself =
        "Run npm audit and dotnet list package --vulnerable before you use the project.";

    private static string Describe(PackageAdvisory advisory) =>
        $"{advisory.Package.Name} {advisory.Package.Version}: {advisory.Summary} ({advisory.Severity}, {advisory.Id}"
        + (advisory.Package.IsDevelopmentOnly ? ", used during development only)" : ")");

    private async Task<RepairOutcome> JudgeAsync(
        Guid originalId,
        List<GenerationCapture> captures,
        List<GenerationCheck> checks,
        CancellationToken cancellationToken)
    {
        var before = await Database.GenerationCaptures
            .Where(capture => capture.GenerationId == originalId && capture.Similarity != null)
            .ToDictionaryAsync(capture => capture.Position, capture => capture.Similarity!.Value, cancellationToken);
        var checksBefore = await Database.GenerationChecks.AsNoTracking()
            .Where(check => check.GenerationId == originalId)
            .ToListAsync(cancellationToken);
        var after = captures
            .Where(capture => capture.Similarity is not null)
            .ToDictionary(capture => capture.Position, capture => capture.Similarity!.Value);
        return VisualRepair.Judge(before, after, checksBefore, checks);
    }
}
