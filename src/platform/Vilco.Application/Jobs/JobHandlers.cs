using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Analysis;
using Vilco.Application.Common;
using Vilco.Domain.DesignAssets;
using Vilco.Domain.Jobs;

namespace Vilco.Application.Jobs;

public static class JobTypes
{
    public const string VerifyAsset = "asset.verify";
    public const string PurgeAsset = "asset.purge";
    public const string PurgeProject = "project.purge";
    public const string AnalyzeScreen = "screen.analyze";
    public const string FinalizeAnalysis = "analysis.finalize";
    public const string WriteFiles = "generation.write";
    public const string BuildProject = "generation.build";
    public const string InspectProject = "generation.inspect";
    public const string PackageProject = "generation.package";
    public const string ImportCode = "code.import";
    public const string WriteCode = "code.write";
    public const string CheckCode = "code.check";
}

/// <summary>A failure that retrying cannot fix.</summary>
public sealed class PermanentJobException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>A failure worth retrying, with a message that is safe to show.</summary>
public sealed class TransientJobException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>The job depends on work that has not finished. It is tried again without using up an attempt.</summary>
public sealed class JobNotReadyException() : Exception("The job is waiting for other work.");

/// <summary>
/// Handlers must be idempotent and must not save: the processor commits their changes together
/// with the job's result.
/// </summary>
public interface IJobHandler
{
    string JobType { get; }

    /// <summary>Must stay below the runner's lease duration.</summary>
    TimeSpan Timeout => TimeSpan.FromMinutes(2);

    Task ExecuteAsync(PlatformJob job, CancellationToken cancellationToken);

    /// <summary>Updates the subject when the job ends without succeeding.</summary>
    Task OnAbandonedAsync(PlatformJob job, CancellationToken cancellationToken);
}

/// <summary>
/// Confirms that the stored object matches what was accepted, then re-encodes it. Users and models only ever
/// see the clean copies.
/// </summary>
public sealed class VerifyAssetHandler(
    IVilcoDbContext database,
    IObjectStorage storage,
    IDesignProcessor processor) : IJobHandler
{
    public string JobType => JobTypes.VerifyAsset;

    public async Task ExecuteAsync(PlatformJob job, CancellationToken cancellationToken)
    {
        var asset = await FindAsync(job, cancellationToken);
        if (asset is null)
        {
            return;
        }

        await using var stored = await storage.OpenReadAsync(asset.StorageKey, cancellationToken)
            ?? throw new PermanentJobException("object_missing", "The stored file is missing.");
        var content = new MemoryStream();
        await stored.CopyToAsync(content, cancellationToken);
        content.Position = 0;
        var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(content, cancellationToken));
        if (!string.Equals(actual, asset.Sha256, StringComparison.Ordinal))
        {
            throw new PermanentJobException("hash_mismatch", "The stored file does not match the upload.");
        }

        content.Position = 0;
        NormalizedImage image;
        try
        {
            image = await processor.NormalizeAsync(content, cancellationToken);
        }
        catch (UndecodableImageException)
        {
            throw new PermanentJobException("undecodable_image", "The file is damaged or not a real image.");
        }

        await SaveVariantAsync(asset, AssetVariantKind.Normalized, image.NormalizedPng, "image/png", cancellationToken);
        await SaveVariantAsync(asset, AssetVariantKind.Thumbnail, image.ThumbnailWebp, "image/webp", cancellationToken);
        asset.MarkReady(image.Width, image.Height);
    }

    public async Task OnAbandonedAsync(PlatformJob job, CancellationToken cancellationToken)
    {
        var asset = await FindAsync(job, cancellationToken);
        if (asset?.ProcessingStatus != AssetProcessingStatus.Pending)
        {
            return;
        }

        if (job.Status == JobStatus.Cancelled)
        {
            asset.MarkCancelled();
        }
        else
        {
            asset.MarkFailed();
        }
    }

    private async Task SaveVariantAsync(
        DesignAsset asset,
        AssetVariantKind kind,
        byte[] content,
        string mediaType,
        CancellationToken cancellationToken)
    {
        var key = $"{asset.StorageKey}-{kind.ToString().ToLowerInvariant()}";
        await storage.PutAsync(key, new MemoryStream(content), mediaType, cancellationToken);
        database.AssetVariants.Add(new AssetVariant
        {
            AssetId = asset.Id,
            Kind = kind,
            StorageKey = key,
            MediaType = mediaType,
        });
    }

    private Task<DesignAsset?> FindAsync(PlatformJob job, CancellationToken cancellationToken) =>
        database.DesignAssets.FirstOrDefaultAsync(
            asset => asset.Id == job.SubjectId && asset.DeletedAtUtc == null,
            cancellationToken);
}

/// <summary>
/// Removes a design file with everything derived from it. Objects go before rows, so a crash never orphans
/// content. Cost records stay.
/// </summary>
public sealed class PurgeAssetHandler(IVilcoDbContext database, IObjectStorage storage) : IJobHandler
{
    public string JobType => JobTypes.PurgeAsset;

    public async Task ExecuteAsync(PlatformJob job, CancellationToken cancellationToken)
    {
        var asset = await database.DesignAssets.FirstOrDefaultAsync(
            candidate => candidate.Id == job.SubjectId,
            cancellationToken);
        if (asset is null)
        {
            return;
        }

        var variants = await database.AssetVariants
            .Where(variant => variant.AssetId == asset.Id)
            .ToListAsync(cancellationToken);
        var screens = await database.DesignScreens
            .Where(screen => screen.AssetId == asset.Id)
            .ToListAsync(cancellationToken);
        var screenIds = screens.ConvertAll(screen => screen.Id);
        var runIds = screens.ConvertAll(screen => screen.RunId);
        var organizationId = await database.Projects.IgnoreQueryFilters()
            .Where(project => project.Id == asset.ProjectId)
            .Select(project => project.OrganizationId)
            .FirstAsync(cancellationToken);

        // Comparisons quote text from every screen, so they go too.
        var artifacts = await database.AnalysisArtifacts
            .Where(artifact => runIds.Contains(artifact.RunId)
                && (artifact.ScreenId == null || screenIds.Contains(artifact.ScreenId.Value)))
            .ToListAsync(cancellationToken);
        var runs = await database.AnalysisRuns.Where(run => runIds.Contains(run.Id)).ToListAsync(cancellationToken);
        foreach (var run in runs)
        {
            var patterns = JsonSerializer.Deserialize<List<SharedPatternData>>(
                run.SharedPatternsJson,
                AnalysisJson.Options)!;
            patterns.RemoveAll(pattern => pattern.ScreenIds.Any(screenIds.Contains));
            run.ReplaceSharedPatterns(JsonSerializer.Serialize(patterns, AnalysisJson.Options));
        }

        var links = await database.ScreenLinks
            .Where(link => screenIds.Contains(link.FromScreenId) || screenIds.Contains(link.ToScreenId))
            .ToListAsync(cancellationToken);

        // Pictures that mark differences show outlines of the design.
        var comparisons = await database.GenerationCaptures
            .Where(capture => capture.AssetId == asset.Id && capture.DifferenceKey != null)
            .ToListAsync(cancellationToken);

        string[] keys =
        [
            asset.StorageKey,
            .. comparisons.Select(capture => capture.DifferenceKey!),
            .. variants.Select(variant => variant.StorageKey),
            .. runIds.Select(runId => AnalysisArtifacts.CrossScreenKey(organizationId, asset.ProjectId, runId)),

            // Computed instead of read from rows, because an unfinished analysis has files but no rows.
            .. screens.SelectMany(screen => new[]
            {
                AnalysisArtifacts.ObservationsKey(organizationId, asset.ProjectId, screen),
                AnalysisArtifacts.AnalysisKey(organizationId, asset.ProjectId, screen),
            }),
        ];
        foreach (var key in keys)
        {
            await storage.DeleteAsync(key, cancellationToken);
        }

        comparisons.ForEach(capture => capture.RemoveDifference());
        database.ScreenLinks.RemoveRange(links);
        database.AnalysisArtifacts.RemoveRange(artifacts);
        database.DesignScreens.RemoveRange(screens);
        database.AssetVariants.RemoveRange(variants);
        database.DesignAssets.Remove(asset);
    }

    public Task OnAbandonedAsync(PlatformJob job, CancellationToken cancellationToken) => Task.CompletedTask;
}
