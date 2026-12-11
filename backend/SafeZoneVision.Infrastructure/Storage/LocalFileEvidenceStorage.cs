using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using SafeZoneVision.Application.Common.Exceptions;
using SafeZoneVision.Application.Common.Interfaces;
using SafeZoneVision.Infrastructure.Options;

namespace SafeZoneVision.Infrastructure.Storage;

/// <summary>
/// Local filesystem implementation of <see cref="IEvidenceStorage"/> with magic-byte validation,
/// size limits, atomic writes, and path-traversal protection.
/// </summary>
public sealed class LocalFileEvidenceStorage : IEvidenceStorage
{
    private static readonly byte[] JpegMagic = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] PngMagic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] RiffMagic = [(byte)'R', (byte)'I', (byte)'F', (byte)'F'];
    private static readonly byte[] WebpMagic = [(byte)'W', (byte)'E', (byte)'B', (byte)'P'];

    private readonly EvidenceStorageOptions _options;

    public LocalFileEvidenceStorage(IOptions<EvidenceStorageOptions> options)
    {
        _options = options.Value;
    }

    public async Task<StoredEvidenceResult> SaveAsync(
        Guid eventId,
        ReadOnlyMemory<byte> content,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        if (content.IsEmpty)
        {
            throw new BusinessValidationException("evidence", "Evidence file cannot be empty.");
        }

        long maxBytes = _options.MaxFileSizeBytes > 0 ? _options.MaxFileSizeBytes : 5 * 1024 * 1024;
        if (content.Length > maxBytes)
        {
            throw new BusinessValidationException(
                "evidence",
                $"Evidence file size ({content.Length} bytes) exceeds maximum allowed size ({maxBytes} bytes).");
        }

        (string detectedContentType, string extension) = DetectAndValidateImageType(content.Span, contentType);

        string sha256 = Convert.ToHexString(SHA256.HashData(content.Span)).ToLowerInvariant();
        DateTime utcNow = DateTime.UtcNow;
        string relativePath = $"{utcNow:yyyy}/{utcNow:MM}/{eventId:N}_{Guid.NewGuid():N}{extension}";

        string fullPath = ResolveSafeFullPath(relativePath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory))
        {
            throw new InvalidOperationException("Failed to determine evidence target directory.");
        }

        Directory.CreateDirectory(directory);

        string tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var fs = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true))
            {
                await fs.WriteAsync(content, cancellationToken);
                await fs.FlushAsync(cancellationToken);
            }

            File.Move(tempPath, fullPath, overwrite: false);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }

        return new StoredEvidenceResult(
            StoragePath: relativePath,
            ContentType: detectedContentType,
            SizeBytes: content.Length,
            Sha256: sha256);
    }

    public Task<EvidenceFileStream?> OpenReadAsync(
        string storagePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryResolveSafeFullPath(storagePath, out string fullPath) || !File.Exists(fullPath))
        {
            return Task.FromResult<EvidenceFileStream?>(null);
        }

        var fileInfo = new FileInfo(fullPath);
        var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);

        string contentType = GetContentTypeFromExtension(Path.GetExtension(fullPath));
        return Task.FromResult<EvidenceFileStream?>(new EvidenceFileStream(stream, contentType, fileInfo.Length));
    }

    public Task DeleteIfExistsAsync(
        string storagePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (TryResolveSafeFullPath(storagePath, out string fullPath))
        {
            TryDeleteFile(fullPath);
        }

        return Task.CompletedTask;
    }

    private static (string ContentType, string Extension) DetectAndValidateImageType(
        ReadOnlySpan<byte> bytes,
        string? declaredContentType)
    {
        string? detectedType = null;
        string? extension = null;

        if (bytes.Length >= JpegMagic.Length && bytes[..JpegMagic.Length].SequenceEqual(JpegMagic))
        {
            detectedType = "image/jpeg";
            extension = ".jpg";
        }
        else if (bytes.Length >= PngMagic.Length && bytes[..PngMagic.Length].SequenceEqual(PngMagic))
        {
            detectedType = "image/png";
            extension = ".png";
        }
        else if (bytes.Length >= 12 &&
                 bytes[..4].SequenceEqual(RiffMagic) &&
                 bytes.Slice(8, 4).SequenceEqual(WebpMagic))
        {
            detectedType = "image/webp";
            extension = ".webp";
        }

        if (detectedType is null || extension is null)
        {
            throw new BusinessValidationException(
                "evidence",
                "Unsupported evidence file format. Only JPEG, PNG, and WebP images are allowed.");
        }

        if (!string.IsNullOrWhiteSpace(declaredContentType))
        {
            string normalizedDeclared = NormalizeContentType(declaredContentType);
            if (!string.Equals(normalizedDeclared, detectedType, StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessValidationException(
                    "evidence",
                    $"Declared content type '{declaredContentType}' does not match detected image type '{detectedType}'.");
            }
        }

        return (detectedType, extension);
    }

    private static string NormalizeContentType(string contentType)
    {
        string trimmed = contentType.Split(';', 2)[0].Trim().ToLowerInvariant();
        return trimmed == "image/jpg" ? "image/jpeg" : trimmed;
    }

    private static string GetContentTypeFromExtension(string extension)
    {
        return extension.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".webp" => "image/webp",
            _ => "application/octet-stream"
        };
    }

    private string ResolveSafeFullPath(string storagePath)
    {
        if (!TryResolveSafeFullPath(storagePath, out string fullPath))
        {
            throw new BusinessValidationException("storagePath", "Invalid evidence storage path.");
        }

        return fullPath;
    }

    private bool TryResolveSafeFullPath(string? storagePath, out string fullPath)
    {
        fullPath = string.Empty;

        if (string.IsNullOrWhiteSpace(storagePath))
        {
            return false;
        }

        string trimmed = storagePath.Trim();
        if (Path.IsPathRooted(trimmed))
        {
            return false;
        }

        string rootPath = string.IsNullOrWhiteSpace(_options.RootPath) ? "storage/evidence" : _options.RootPath;
        string rootFullPath = Path.GetFullPath(rootPath);
        string rootPrefix = rootFullPath.EndsWith(Path.DirectorySeparatorChar)
            ? rootFullPath
            : rootFullPath + Path.DirectorySeparatorChar;

        string normalizedRelative = trimmed.Replace('/', Path.DirectorySeparatorChar);
        string candidateFullPath = Path.GetFullPath(Path.Combine(rootFullPath, normalizedRelative));

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!candidateFullPath.StartsWith(rootPrefix, comparison))
        {
            return false;
        }

        fullPath = candidateFullPath;
        return true;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }
}
