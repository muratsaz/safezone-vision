namespace SafeZoneVision.Application.Common.Interfaces;

/// <summary>
/// Metadata returned after validating and persisting an evidence image file.
/// </summary>
public sealed record StoredEvidenceResult(
    string StoragePath,
    string ContentType,
    long SizeBytes,
    string Sha256);

/// <summary>
/// Readable evidence file stream paired with its validated content type and size.
/// </summary>
public sealed class EvidenceFileStream : IAsyncDisposable, IDisposable
{
    public EvidenceFileStream(Stream content, string contentType, long sizeBytes)
    {
        Content = content;
        ContentType = contentType;
        SizeBytes = sizeBytes;
    }

    public Stream Content { get; }

    public string ContentType { get; }

    public long SizeBytes { get; }

    public void Dispose() => Content.Dispose();

    public ValueTask DisposeAsync() => Content.DisposeAsync();
}

/// <summary>
/// Abstraction for storing, streaming, and cleaning up violation evidence images.
/// </summary>
public interface IEvidenceStorage
{
    Task<StoredEvidenceResult> SaveAsync(
        Guid eventId,
        ReadOnlyMemory<byte> content,
        string contentType,
        CancellationToken cancellationToken = default);

    Task<EvidenceFileStream?> OpenReadAsync(
        string storagePath,
        CancellationToken cancellationToken = default);

    Task DeleteIfExistsAsync(
        string storagePath,
        CancellationToken cancellationToken = default);
}
