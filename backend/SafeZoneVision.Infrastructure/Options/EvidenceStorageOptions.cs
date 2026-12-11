namespace SafeZoneVision.Infrastructure.Options;

public sealed class EvidenceStorageOptions
{
    public const string SectionName = "EvidenceStorage";

    public string RootPath { get; set; } = "storage/evidence";

    public long MaxFileSizeBytes { get; set; } = 5 * 1024 * 1024;
}
