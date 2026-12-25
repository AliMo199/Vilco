namespace Vilco.Domain.DesignAssets;

public enum AssetVariantKind
{
    Normalized,
    Thumbnail,
}

/// <summary>A clean re-encoding of an uploaded image. Only variants are shown or analyzed.</summary>
public sealed class AssetVariant
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid AssetId { get; init; }

    public required AssetVariantKind Kind { get; init; }

    public required string StorageKey { get; init; }

    public required string MediaType { get; init; }
}
