using SafeZoneVision.Application.Common.Interfaces;

namespace SafeZoneVision.IntegrationTests.Infrastructure;

public sealed class FailingEvidenceStorage : IEvidenceStorage
{
    public Task<StoredEvidenceResult> SaveAsync(
        Guid eventId,
        ReadOnlyMemory<byte> content,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        throw new IOException("Simulated disk full");
    }

    public Task<EvidenceFileStream?> OpenReadAsync(
        string storagePath,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult<EvidenceFileStream?>(null);
    }

    public Task DeleteIfExistsAsync(
        string storagePath,
        CancellationToken cancellationToken = default)
    {
        return Task.CompletedTask;
    }
}
