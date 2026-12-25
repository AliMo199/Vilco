using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Common;
using Vilco.Domain.DesignAssets;
using Vilco.Domain.Jobs;

namespace Vilco.Application.Jobs;

public static class JobTypes
{
    public const string VerifyAsset = "asset.verify";
    public const string PurgeAsset = "asset.purge";
}

/// <summary>A failure that retrying cannot fix.</summary>
public sealed class PermanentJobException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Handlers must be idempotent and must not save: the processor commits their changes together
/// with the job's result.
/// </summary>
public interface IJobHandler
{
    string JobType { get; }

    Task ExecuteAsync(PlatformJob job, CancellationToken cancellationToken);

    /// <summary>Updates the subject when the job ends without succeeding.</summary>
    Task OnAbandonedAsync(PlatformJob job, CancellationToken cancellationToken);
}

/// <summary>Confirms that the stored object matches what was accepted before anyone can use it.</summary>
public sealed class VerifyAssetHandler(IVilcoDbContext database, IObjectStorage storage) : IJobHandler
{
    public string JobType => JobTypes.VerifyAsset;

    public async Task ExecuteAsync(PlatformJob job, CancellationToken cancellationToken)
    {
        var asset = await FindAsync(job, cancellationToken);
        if (asset is null)
        {
            return;
        }

        await using var content = await storage.OpenReadAsync(asset.StorageKey, cancellationToken)
            ?? throw new PermanentJobException("object_missing", "The stored file is missing.");
        var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(content, cancellationToken));
        if (!string.Equals(actual, asset.Sha256, StringComparison.Ordinal))
        {
            throw new PermanentJobException("hash_mismatch", "The stored file does not match the upload.");
        }

        asset.MarkReady();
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

    private Task<DesignAsset?> FindAsync(PlatformJob job, CancellationToken cancellationToken) =>
        database.DesignAssets.FirstOrDefaultAsync(
            asset => asset.Id == job.SubjectId && asset.DeletedAtUtc == null,
            cancellationToken);
}

/// <summary>Removes the stored object first, then the row, so a crash never orphans content.</summary>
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

        await storage.DeleteAsync(asset.StorageKey, cancellationToken);
        database.DesignAssets.Remove(asset);
    }

    public Task OnAbandonedAsync(PlatformJob job, CancellationToken cancellationToken) => Task.CompletedTask;
}
