namespace Vilco.Domain.DesignAssets;

public enum AssetProcessingStatus
{
    Pending,
    Ready,
    Failed,
    Cancelled,
}

public sealed class DesignAsset
{
    public const int FileNameMaxLength = 255;

    private DesignAsset()
    {
    }

    public Guid Id { get; private set; }

    public Guid ProjectId { get; private set; }

    public string OriginalFileName { get; private set; } = string.Empty;

    public string MediaType { get; private set; } = string.Empty;

    public long FileSizeBytes { get; private set; }

    public string Sha256 { get; private set; } = string.Empty;

    public string StorageKey { get; private set; } = string.Empty;

    public AssetProcessingStatus ProcessingStatus { get; private set; }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public int VerificationRun { get; private set; }

    public Guid UploadedByUserId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime? DeletedAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static DesignAsset Create(
        Guid id,
        Guid projectId,
        string fileName,
        string mediaType,
        long sizeBytes,
        string sha256,
        string storageKey,
        int width,
        int height,
        Guid uploadedByUserId,
        DateTime nowUtc) => new()
        {
            Id = id,
            ProjectId = projectId,
            OriginalFileName = fileName,
            MediaType = mediaType,
            FileSizeBytes = sizeBytes,
            Sha256 = sha256,
            StorageKey = storageKey,
            Width = width,
            Height = height,
            ProcessingStatus = AssetProcessingStatus.Pending,
            VerificationRun = 1,
            UploadedByUserId = uploadedByUserId,
            CreatedAtUtc = nowUtc,
        };

    /// <summary>Takes the decoded size, which can differ from the header when the image is rotated.</summary>
    public void MarkReady(int width, int height)
    {
        ProcessingStatus = AssetProcessingStatus.Ready;
        Width = width;
        Height = height;
    }

    public void MarkFailed() => ProcessingStatus = AssetProcessingStatus.Failed;

    public void MarkCancelled() => ProcessingStatus = AssetProcessingStatus.Cancelled;

    /// <summary>Replaces the stored object reference and starts a new verification run.</summary>
    public void RestartVerification(string storageKey)
    {
        StorageKey = storageKey;
        ProcessingStatus = AssetProcessingStatus.Pending;
        VerificationRun++;
    }

    public void MarkDeleted(DateTime nowUtc) => DeletedAtUtc = nowUtc;
}
