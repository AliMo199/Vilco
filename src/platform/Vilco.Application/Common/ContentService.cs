using Microsoft.EntityFrameworkCore;

namespace Vilco.Application.Common;

public sealed record LinkedContent(Stream Content, string MediaType, string FileName, bool IsDownload);

/// <summary>Opens content for a signed link. The link itself is the authorization.</summary>
public sealed class ContentService(IVilcoDbContext database, IObjectStorage storage, IContentLinkService links)
{
    public async Task<LinkedContent> OpenAsync(string token, CancellationToken cancellationToken)
    {
        var (kind, id) = links.Read(token) ?? throw NotFound();
        var (key, mediaType, fileName) = kind switch
        {
            ContentKind.Variant => await FindVariantAsync(id, cancellationToken),
            ContentKind.Capture => (
                await database.GenerationCaptures
                    .Where(capture => capture.Id == id)
                    .Select(capture => capture.StorageKey)
                    .FirstOrDefaultAsync(cancellationToken),
                "image/png",
                "page.png"),
            ContentKind.Difference => (
                await database.GenerationCaptures
                    .Where(capture => capture.Id == id)
                    .Select(capture => capture.DifferenceKey)
                    .FirstOrDefaultAsync(cancellationToken),
                "image/png",
                "difference.png"),
            ContentKind.Code => (
                await database.CodeVersions
                    .Where(version => version.Id == id)
                    .Select(version => version.ArchiveKey)
                    .FirstOrDefaultAsync(cancellationToken),
                "application/zip",
                "code.zip"),
            ContentKind.Patch => (
                await database.CodeChanges
                    .Where(change => change.Id == id)
                    .Select(change => change.PatchKey)
                    .FirstOrDefaultAsync(cancellationToken),
                "text/x-patch",
                "change.patch"),
            _ => (
                await database.Generations
                    .Where(generation => generation.Id == id)
                    .Select(generation => generation.ArchiveKey)
                    .FirstOrDefaultAsync(cancellationToken),
                "application/zip",
                "vilco-project.zip"),
        };
        var content = key is null ? null : await storage.OpenReadAsync(key, cancellationToken);
        return content is null
            ? throw NotFound()
            : new LinkedContent(content, mediaType, fileName, kind is ContentKind.Archive or ContentKind.Code or ContentKind.Patch);
    }

    private static ResourceNotFoundException NotFound() => new("Content");

    private async Task<(string? Key, string MediaType, string FileName)> FindVariantAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var found = await database.AssetVariants.AsNoTracking()
            .Where(variant => variant.Id == id)
            .Join(
                database.DesignAssets.Where(asset => asset.DeletedAtUtc == null),
                variant => variant.AssetId,
                asset => asset.Id,
                (variant, asset) => new { variant.StorageKey, variant.MediaType, asset.OriginalFileName })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw NotFound();
        var extension = found.MediaType == "image/png" ? ".png" : ".webp";
        return (found.StorageKey, found.MediaType, Path.ChangeExtension(found.OriginalFileName, extension));
    }
}
