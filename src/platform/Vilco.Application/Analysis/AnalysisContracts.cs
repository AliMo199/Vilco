using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vilco.Application.Analysis;

// Mirrors services/src/vilco_services/contracts.py. Unknown, missing or null members are errors.
public sealed record BoundsData(double X, double Y, double Width, double Height);

public sealed record TextObservation(
    string Id,
    string Text,
    double Score,
    BoundsData Bounds,
    int HeightPixels,
    string Color);

public sealed record RegionObservation(
    string Id,
    BoundsData Bounds,
    string Fill,
    string? Border,
    int RadiusPixels,
    bool IsPicture);

public sealed record ColorShare(string Color, double Share);

public sealed record ScreenObservations(
    string SchemaVersion,
    int Width,
    int Height,
    IReadOnlyList<TextObservation> Texts,
    IReadOnlyList<RegionObservation> Regions,
    IReadOnlyList<ColorShare> Colors);

public sealed record ElementData(
    string Key,
    string Type,
    string Name,
    string? Text,
    BoundsData Bounds,
    string? ParentKey,
    IReadOnlyList<string> EvidenceIds,
    string EvidenceStatus,
    string Confidence);

public sealed record ScreenAnalysis(
    string SchemaVersion,
    string Name,
    string Purpose,
    IReadOnlyList<ElementData> Elements,
    IReadOnlyList<string> Warnings);

/// <summary>Measured in screenshot pixels.</summary>
public sealed record ElementStyle(
    string? Fill,
    string? Border,
    int? RadiusPixels,
    string? TextColor,
    int? TextHeightPixels);

public sealed record NormalizedImage(int Width, int Height, byte[] NormalizedPng, byte[] ThumbnailWebp);

public sealed record Observation(ScreenObservations Observations, ScreenAnalysis LocalAnalysis);

public sealed record CrossScreenInput(Guid ScreenId, ScreenObservations Observations, ScreenAnalysis Analysis);

public sealed record TokenData(string Category, string Name, string Value, int UsageCount);

public sealed record SharedPatternData(string Type, string Text, IReadOnlyList<Guid> ScreenIds);

public sealed record NavigationData(Guid FromScreenId, string ElementKey, Guid ToScreenId, string Reason);

public sealed record CrossScreenAnalysis(
    string SchemaVersion,
    IReadOnlyList<TokenData> Tokens,
    IReadOnlyList<SharedPatternData> SharedPatterns,
    IReadOnlyList<NavigationData> Navigation);

public sealed record ExpectedElement(string Id, string Type, string Name, string? Text, BoundsData Bounds);

/// <summary>Kind is missing, position, size, typography or color.</summary>
public sealed record PageDifference(string Kind, string Severity, string ElementId, string ElementName, string Message);

/// <summary>How far a found element is from its place in the design, in CSS pixels.</summary>
public sealed record ElementMeasurement(string ElementId, int OffsetX, int OffsetY, double HeightRatio);

public sealed record PageComparison(
    double Similarity,
    double ChangedPixels,
    int ExpectedCount,
    int FoundCount,
    IReadOnlyList<PageDifference> Differences,
    IReadOnlyList<ElementMeasurement> Measurements,
    byte[] DifferencePng);

public sealed record ExternalProvider(string Provider, string Model);

public sealed record ModelExecutionData(
    string Provider,
    string Model,
    string PromptVersion,
    string Outcome,
    int InputTokens,
    int OutputTokens,
    decimal EstimatedCostUsd,
    int LatencyMs,
    string? RequestId);

public sealed record AiScreenResult(
    ScreenAnalysis? Analysis,
    string? FailureCode,
    bool Retryable,
    IReadOnlyList<ModelExecutionData> Executions);

public sealed class UndecodableImageException() : Exception("The image could not be decoded.");

/// <summary>Decodes and measures images. The API process never decodes them itself.</summary>
public interface IDesignProcessor
{
    Task<NormalizedImage> NormalizeAsync(Stream image, CancellationToken cancellationToken);

    Task<Observation> ObserveAsync(Stream image, CancellationToken cancellationToken);

    Task<CrossScreenAnalysis> CompareAsync(
        IReadOnlyList<CrossScreenInput> screens,
        CancellationToken cancellationToken);

    /// <summary>Throws <see cref="UndecodableImageException"/> when the pictures cannot be compared.</summary>
    Task<PageComparison> ComparePageAsync(
        byte[] designPng,
        byte[] pagePng,
        int pageWidth,
        IReadOnlyList<ExpectedElement> elements,
        CancellationToken cancellationToken);
}

public interface IAiOrchestrator
{
    /// <summary>Returns null when no external provider is configured.</summary>
    Task<ExternalProvider?> GetProviderAsync(CancellationToken cancellationToken);

    Task<AiScreenResult> AnalyzeScreenAsync(
        byte[] imagePng,
        ScreenObservations observations,
        CancellationToken cancellationToken);
}

/// <summary>Saves costs outside the job's transaction, so a failed job still counts against its budget.</summary>
public interface IModelExecutionLog
{
    Task RecordAsync(IReadOnlyList<Domain.Analysis.ModelExecution> executions, CancellationToken cancellationToken);
}

public sealed record AnalysisLimits
{
    public int MaxScreensPerRun { get; init; } = 30;

    /// <summary>Checked before each screen, so screens already in progress can exceed it slightly.</summary>
    public decimal MaxCostPerRunUsd { get; init; } = 2.00m;
}

public static class AnalysisJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };
}
