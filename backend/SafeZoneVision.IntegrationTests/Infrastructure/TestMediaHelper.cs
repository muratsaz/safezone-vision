using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using SafeZoneVision.Domain.Enums;

namespace SafeZoneVision.IntegrationTests.Infrastructure;

public static class TestMediaHelper
{
    public static readonly JsonSerializerOptions ApiJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// Minimal valid 1x1 transparent PNG image with authentic PNG signature (89 50 4E 47 0D 0A 1A 0A).
    /// </summary>
    public static byte[] CreateValidPngBytes()
    {
        return Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");
    }

    /// <summary>
    /// Minimal valid 1x1 JPEG image with authentic JPEG SOI/APP0/EOI markers (FF D8 FF ... FF D9).
    /// </summary>
    public static byte[] CreateValidJpegBytes()
    {
        return
        [
            0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01,
            0x01, 0x01, 0x00, 0x48, 0x00, 0x48, 0x00, 0x00, 0xFF, 0xDB, 0x00, 0x43,
            0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
            0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
            0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
            0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
            0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
            0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x00, 0x01, 0x00,
            0x01, 0x01, 0x01, 0x11, 0x00, 0xFF, 0xC4, 0x00, 0x14, 0x00, 0x01, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x00, 0x3F,
            0x00, 0x7F, 0x00, 0xFF, 0xD9
        ];
    }

    public static MultipartFormDataContent BuildViolationIngestForm(
        Guid eventId,
        Guid cameraId,
        ViolationType violationType,
        DateTime occurredAtUtc,
        byte[] imageBytes,
        string contentType = "image/png",
        string fileName = "evidence.png",
        Guid? dangerZoneId = null,
        string? trackId = null,
        double? modelScore = null,
        string? modelScoreSubject = null)
    {
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(eventId.ToString()), "EventId");
        form.Add(new StringContent(cameraId.ToString()), "CameraId");
        form.Add(new StringContent(violationType.ToString()), "ViolationType");
        form.Add(new StringContent(occurredAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)), "OccurredAtUtc");

        if (dangerZoneId.HasValue)
        {
            form.Add(new StringContent(dangerZoneId.Value.ToString()), "DangerZoneId");
        }

        if (trackId is not null)
        {
            form.Add(new StringContent(trackId), "TrackId");
        }

        if (modelScore.HasValue)
        {
            form.Add(new StringContent(modelScore.Value.ToString(CultureInfo.InvariantCulture)), "ModelScore");
        }

        if (modelScoreSubject is not null)
        {
            form.Add(new StringContent(modelScoreSubject), "ModelScoreSubject");
        }

        var fileContent = new ByteArrayContent(imageBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(fileContent, "EvidenceImage", fileName);

        return form;
    }
}
