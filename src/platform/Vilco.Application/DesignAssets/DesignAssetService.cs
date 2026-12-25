using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Common;
using Vilco.Application.Jobs;
using Vilco.Domain.DesignAssets;
using Vilco.Domain.Jobs;
using Vilco.Domain.Organizations;
using Vilco.Domain.Projects;

namespace Vilco.Application.DesignAssets;

public sealed record UploadLimits
{
    public long MaxFileBytes { get; init; } = 20 * 1024 * 1024;

    public int MaxSidePixels { get; init; } = 12_000;

    public long MaxTotalPixels { get; init; } = 50_000_000;

    public int MaxAssetsPerProject { get; init; } = 100;
}

public sealed record DesignAssetDto(
    Guid Id,
    Guid ProjectId,
    string FileName,
    string MediaType,
    long FileSizeBytes,
    int Width,
    int Height,
    AssetProcessingStatus ProcessingStatus,
    DateTime CreatedAtUtc);

public sealed record UploadResult(DesignAssetDto Asset, bool Created);

public sealed record AssetContent(Stream Content, string MediaType, string FileName);

public sealed class DesignAssetService(
    IVilcoDbContext database,
    AccessControl access,
    ActivityRecorder activity,
    IRequestContext request,
    IObjectStorage storage,
    IContentLinkService links,
    UploadLimits limits,
    TimeProvider clock)
{
    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    /// <summary>Checks access and state before the request body is read.</summary>
    public async Task<Project> AuthorizeUploadAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Member, cancellationToken);
        project.EnsureDesignChangeAllowed();
        return project;
    }

    /// <summary>Stores an image. Re-uploading identical content returns the existing asset.</summary>
    public async Task<UploadResult> UploadAsync(
        Project project,
        string? fileName,
        Stream content,
        CancellationToken cancellationToken)
    {
        var image = InspectOrReject(content);
        content.Position = 0;
        var sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(content, cancellationToken));

        var existing = await FindByHashAsync(project.Id, sha256, cancellationToken);
        if (existing is { ProcessingStatus: AssetProcessingStatus.Pending or AssetProcessingStatus.Ready })
        {
            return new UploadResult(ToDto(existing), Created: false);
        }

        if (existing is null)
        {
            var count = await database.DesignAssets.CountAsync(
                asset => asset.ProjectId == project.Id && asset.DeletedAtUtc == null,
                cancellationToken);
            if (count >= limits.MaxAssetsPerProject)
            {
                throw new ConflictException(
                    "asset_limit",
                    $"A project can hold at most {limits.MaxAssetsPerProject} design files.");
            }
        }

        var assetId = existing?.Id ?? Guid.CreateVersion7();
        var storageKey = $"org/{project.OrganizationId:N}/project/{project.Id:N}/design/{assetId:N}/{Guid.NewGuid():N}";
        content.Position = 0;
        await storage.PutAsync(storageKey, content, image.MediaType, cancellationToken);

        try
        {
            await MarkUploadingAsync(project.Id, cancellationToken);
            return await SaveUploadAsync(project, existing, assetId, fileName, content.Length, image, sha256, storageKey, cancellationToken);
        }
        catch (Exception exception)
        {
            // The object is unreferenced, so remove it even when the request was cancelled.
            await storage.DeleteAsync(storageKey, CancellationToken.None);
            if (exception is not DbUpdateException)
            {
                throw;
            }

            // A parallel upload of the same bytes may have won the unique index.
            var winner = await FindByHashAsync(project.Id, sha256, cancellationToken);
            if (winner is null || winner.Id == assetId)
            {
                throw;
            }

            return new UploadResult(ToDto(winner), Created: false);
        }
    }

    public async Task<Page<DesignAssetDto>> ListAsync(
        Guid projectId,
        int pageNumber,
        int pageSize,
        CancellationToken cancellationToken)
    {
        await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        var page = await database.DesignAssets.AsNoTracking()
            .Where(asset => asset.ProjectId == projectId && asset.DeletedAtUtc == null)
            .OrderBy(asset => asset.CreatedAtUtc)
            .ThenBy(asset => asset.Id)
            .ToPageAsync(pageNumber, pageSize, cancellationToken);
        return new Page<DesignAssetDto>([.. page.Items.Select(ToDto)], page.PageNumber, page.PageSize, page.TotalCount);
    }

    public async Task<ContentLink> CreateLinkAsync(
        Guid projectId,
        Guid assetId,
        AssetVariantKind kind,
        CancellationToken cancellationToken)
    {
        await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        var asset = await FindAsync(projectId, assetId, cancellationToken);
        if (asset.ProcessingStatus != AssetProcessingStatus.Ready)
        {
            throw new ConflictException("asset_not_ready", "This file has not passed verification.");
        }

        var variantId = await database.AssetVariants
            .Where(variant => variant.AssetId == asset.Id && variant.Kind == kind)
            .Select(variant => (Guid?)variant.Id)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new ResourceNotFoundException("Preview");
        return links.CreateVariantLink(variantId);
    }

    /// <summary>Opens content for a signed link. The link itself is the authorization.</summary>
    public async Task<AssetContent> OpenLinkAsync(string token, CancellationToken cancellationToken)
    {
        var variantId = links.ReadVariantId(token) ?? throw new ResourceNotFoundException("Content");
        var found = await database.AssetVariants.AsNoTracking()
            .Where(variant => variant.Id == variantId)
            .Join(
                database.DesignAssets.Where(asset => asset.DeletedAtUtc == null),
                variant => variant.AssetId,
                asset => asset.Id,
                (variant, asset) => new { variant.StorageKey, variant.MediaType, asset.OriginalFileName })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new ResourceNotFoundException("Content");
        var content = await storage.OpenReadAsync(found.StorageKey, cancellationToken)
            ?? throw new ResourceNotFoundException("Content");
        var extension = found.MediaType == "image/png" ? ".png" : ".webp";
        return new AssetContent(content, found.MediaType, Path.ChangeExtension(found.OriginalFileName, extension));
    }

    public async Task DeleteAsync(Guid projectId, Guid assetId, CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Member, cancellationToken);
        project.EnsureDesignChangeAllowed();
        var asset = await FindAsync(projectId, assetId, cancellationToken);
        asset.MarkDeleted(NowUtc);
        database.Jobs.Add(PlatformJob.Create(
            projectId,
            JobTypes.PurgeAsset,
            assetId,
            $"{JobTypes.PurgeAsset}:{assetId:N}",
            request.CorrelationId,
            NowUtc,
            maxAttempts: 10));
        activity.Audit("design_asset.deleted", "design_asset", assetId, project.OrganizationId, projectId);
        await database.SaveChangesAsync(cancellationToken);
    }

    // A conditional update instead of a tracked change, so that parallel first uploads
    // do not fail each other's concurrency check.
    private async Task MarkUploadingAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var now = NowUtc;
        await database.Projects
            .Where(project => project.Id == projectId && project.Status == ProjectStatus.Draft)
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(project => project.Status, ProjectStatus.Uploading)
                    .SetProperty(project => project.UpdatedAtUtc, now),
                cancellationToken);
    }

    private async Task<UploadResult> SaveUploadAsync(
        Project project,
        DesignAsset? existing,
        Guid assetId,
        string? fileName,
        long sizeBytes,
        ImageInfo image,
        string sha256,
        string storageKey,
        CancellationToken cancellationToken)
    {
        var asset = existing;
        if (asset is null)
        {
            asset = DesignAsset.Create(
                assetId,
                project.Id,
                FileNames.Sanitize(fileName, image.Extension),
                image.MediaType,
                sizeBytes,
                sha256,
                storageKey,
                image.Width,
                image.Height,
                request.UserId,
                NowUtc);
            database.DesignAssets.Add(asset);
        }
        else
        {
            asset.RestartVerification(storageKey);
        }

        var job = PlatformJob.Create(
            project.Id,
            JobTypes.VerifyAsset,
            asset.Id,
            $"{JobTypes.VerifyAsset}:{asset.Id:N}:{asset.VerificationRun}",
            request.CorrelationId,
            NowUtc);
        database.Jobs.Add(job);
        activity.Audit(
            "design_asset.uploaded",
            "design_asset",
            asset.Id,
            project.OrganizationId,
            project.Id,
            new { asset.MediaType, asset.FileSizeBytes });
        activity.Publish(
            "DesignUploadAccepted",
            project.Id,
            job.Id,
            new { assetId = asset.Id, asset.MediaType, asset.FileSizeBytes, asset.Width, asset.Height });
        await database.SaveChangesAsync(cancellationToken);
        return new UploadResult(ToDto(asset), Created: true);
    }

    private ImageInfo InspectOrReject(Stream content)
    {
        if (content.Length > limits.MaxFileBytes)
        {
            throw new UploadRejectedException(
                "file_too_large",
                $"Files can be at most {limits.MaxFileBytes / (1024 * 1024)} MB.",
                tooLarge: true);
        }

        var image = ImageInspector.Inspect(content)
            ?? throw new UploadRejectedException(
                "unsupported_content",
                "The file content is not a valid PNG, JPEG or WebP image.");
        if (image.Width > limits.MaxSidePixels
            || image.Height > limits.MaxSidePixels
            || (long)image.Width * image.Height > limits.MaxTotalPixels)
        {
            throw new UploadRejectedException(
                "dimensions_too_large",
                $"Images can be at most {limits.MaxSidePixels} px per side and "
                + $"{limits.MaxTotalPixels / 1_000_000} megapixels.",
                tooLarge: true);
        }

        return image;
    }

    private Task<DesignAsset?> FindByHashAsync(Guid projectId, string sha256, CancellationToken cancellationToken) =>
        database.DesignAssets.FirstOrDefaultAsync(
            asset => asset.ProjectId == projectId && asset.Sha256 == sha256 && asset.DeletedAtUtc == null,
            cancellationToken);

    private async Task<DesignAsset> FindAsync(Guid projectId, Guid assetId, CancellationToken cancellationToken) =>
        await database.DesignAssets.FirstOrDefaultAsync(
            asset => asset.Id == assetId && asset.ProjectId == projectId && asset.DeletedAtUtc == null,
            cancellationToken)
        ?? throw new ResourceNotFoundException("Design file");

    private static DesignAssetDto ToDto(DesignAsset asset) => new(
        asset.Id,
        asset.ProjectId,
        asset.OriginalFileName,
        asset.MediaType,
        asset.FileSizeBytes,
        asset.Width,
        asset.Height,
        asset.ProcessingStatus,
        asset.CreatedAtUtc);
}
