using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using SafeZoneVision.Application.Contracts.Cameras;
using SafeZoneVision.Application.Contracts.DangerZones;
using SafeZoneVision.Application.Contracts.ServiceApiKeys;
using SafeZoneVision.Application.Contracts.Sites;
using SafeZoneVision.Domain.Enums;
using SafeZoneVision.IntegrationTests.Infrastructure;
using Xunit;

namespace SafeZoneVision.IntegrationTests;

[Collection(SafeZoneTestCollection.Name)]
public sealed class PolygonAndZoneValidationTests
{
    private readonly SafeZoneApiFactory _factory;

    public PolygonAndZoneValidationTests(SafeZoneApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PolygonValidation_AcceptsValidPolygon_AndRejectsInvalidGeometriesWith400ValidationProblem()
    {
        (HttpClient adminClient, _) = await _factory.CreateAuthenticatedClientAsync(
            SafeZoneApiFactory.AdminEmail, SafeZoneApiFactory.AdminPassword);
        using var _admin = adminClient;

        SiteDto site = (await (await adminClient.PostAsJsonAsync(
            "/api/sites", new CreateSiteRequest($"Poly Site {Guid.NewGuid():N}")))
            .Content.ReadFromJsonAsync<SiteDto>(TestMediaHelper.ApiJsonOptions))!;

        CameraDto camera = (await (await adminClient.PostAsJsonAsync(
            "/api/cameras", new CreateCameraRequest(site.Id, "Poly Cam", CameraSourceType.VideoFile, "samples/poly.mp4")))
            .Content.ReadFromJsonAsync<CameraDto>(TestMediaHelper.ApiJsonOptions))!;

        // 1. Valid normalized polygon (4 distinct vertices in [0,1]) -> 201 Created
        HttpResponseMessage validResp = await adminClient.PostAsJsonAsync(
            $"/api/cameras/{camera.Id}/danger-zones",
            new CreateDangerZoneRequest(
                camera.Id,
                "Valid Zone",
                [
                    new PolygonPointDto(0.1, 0.2),
                    new PolygonPointDto(0.8, 0.2),
                    new PolygonPointDto(0.85, 0.9),
                    new PolygonPointDto(0.15, 0.9)
                ]));
        Assert.Equal(HttpStatusCode.Created, validResp.StatusCode);

        // 2. < 3 vertices -> 400 ValidationProblemDetails
        await AssertInvalidPolygonAsync(
            adminClient,
            camera.Id,
            "Too Few Vertices",
            [new PolygonPointDto(0.1, 0.1), new PolygonPointDto(0.9, 0.9)]);

        // 3. Out-of-range coordinate (1.2) -> 400
        await AssertInvalidPolygonAsync(
            adminClient,
            camera.Id,
            "Out of Range High",
            [
                new PolygonPointDto(0.1, 0.1),
                new PolygonPointDto(1.2, 0.1),
                new PolygonPointDto(0.8, 0.8),
                new PolygonPointDto(0.1, 0.8)
            ]);

        // 4. Out-of-range coordinate (-0.1) -> 400
        await AssertInvalidPolygonAsync(
            adminClient,
            camera.Id,
            "Out of Range Negative",
            [
                new PolygonPointDto(-0.1, 0.1),
                new PolygonPointDto(0.8, 0.1),
                new PolygonPointDto(0.8, 0.8),
                new PolygonPointDto(0.1, 0.8)
            ]);

        // 5. Collinear zero-area vertices -> 400
        await AssertInvalidPolygonAsync(
            adminClient,
            camera.Id,
            "Collinear Zero Area",
            [
                new PolygonPointDto(0.1, 0.1),
                new PolygonPointDto(0.5, 0.5),
                new PolygonPointDto(0.9, 0.9)
            ]);

        // 6. Self-intersecting bowtie polygon -> 400
        await AssertInvalidPolygonAsync(
            adminClient,
            camera.Id,
            "Self Intersecting Bowtie",
            [
                new PolygonPointDto(0.1, 0.1),
                new PolygonPointDto(0.9, 0.9),
                new PolygonPointDto(0.9, 0.1),
                new PolygonPointDto(0.1, 0.9)
            ]);
    }

    [Fact]
    public async Task IngestValidation_RejectsCrossCameraDangerZone_WhitespaceModelScoreSubject_AndScoreOnDangerZoneEntry()
    {
        (HttpClient adminClient, _) = await _factory.CreateAuthenticatedClientAsync(
            SafeZoneApiFactory.AdminEmail, SafeZoneApiFactory.AdminPassword);
        using var _admin = adminClient;

        SiteDto site = (await (await adminClient.PostAsJsonAsync(
            "/api/sites", new CreateSiteRequest($"CrossCam Site {Guid.NewGuid():N}")))
            .Content.ReadFromJsonAsync<SiteDto>(TestMediaHelper.ApiJsonOptions))!;

        CameraDto camA = (await (await adminClient.PostAsJsonAsync(
            "/api/cameras", new CreateCameraRequest(site.Id, "Cam A", CameraSourceType.VideoFile, "samples/a.mp4")))
            .Content.ReadFromJsonAsync<CameraDto>(TestMediaHelper.ApiJsonOptions))!;

        CameraDto camB = (await (await adminClient.PostAsJsonAsync(
            "/api/cameras", new CreateCameraRequest(site.Id, "Cam B", CameraSourceType.VideoFile, "samples/b.mp4")))
            .Content.ReadFromJsonAsync<CameraDto>(TestMediaHelper.ApiJsonOptions))!;

        DangerZoneDto zoneOnCamA = (await (await adminClient.PostAsJsonAsync(
            $"/api/cameras/{camA.Id}/danger-zones",
            new CreateDangerZoneRequest(
                camA.Id,
                "Cam A Zone",
                [
                    new PolygonPointDto(0.1, 0.1),
                    new PolygonPointDto(0.5, 0.1),
                    new PolygonPointDto(0.5, 0.5),
                    new PolygonPointDto(0.1, 0.5)
                ])))
            .Content.ReadFromJsonAsync<DangerZoneDto>(TestMediaHelper.ApiJsonOptions))!;

        DangerZoneDto zoneOnCamB = (await (await adminClient.PostAsJsonAsync(
            $"/api/cameras/{camB.Id}/danger-zones",
            new CreateDangerZoneRequest(
                camB.Id,
                "Cam B Zone",
                [
                    new PolygonPointDto(0.2, 0.2),
                    new PolygonPointDto(0.8, 0.2),
                    new PolygonPointDto(0.8, 0.8),
                    new PolygonPointDto(0.2, 0.8)
                ])))
            .Content.ReadFromJsonAsync<DangerZoneDto>(TestMediaHelper.ApiJsonOptions))!;

        CreateServiceApiKeyResponse key = (await (await adminClient.PostAsJsonAsync(
            "/api/service-api-keys",
            new CreateServiceApiKeyRequest($"Validation Key {Guid.NewGuid():N}", CameraIds: [camA.Id, camB.Id])))
            .Content.ReadFromJsonAsync<CreateServiceApiKeyResponse>(TestMediaHelper.ApiJsonOptions))!;

        using HttpClient aiClient = _factory.CreateClient();
        aiClient.DefaultRequestHeaders.Add("X-API-Key", key.ApiKey);
        byte[] pngBytes = TestMediaHelper.CreateValidPngBytes();

        // 1. DangerZoneEntry with DangerZoneId belonging to a DIFFERENT camera -> 400 Bad Request
        using MultipartFormDataContent crossCameraForm = TestMediaHelper.BuildViolationIngestForm(
            eventId: Guid.NewGuid(),
            cameraId: camA.Id,
            violationType: ViolationType.DangerZoneEntry,
            occurredAtUtc: DateTime.UtcNow,
            imageBytes: pngBytes,
            dangerZoneId: zoneOnCamB.Id);

        HttpResponseMessage crossCamResp = await aiClient.PostAsync("/api/ingest/violations", crossCameraForm);
        Assert.Equal(HttpStatusCode.BadRequest, crossCamResp.StatusCode);

        // 2. NoHelmet with ModelScore = 0.91 and whitespace/TAB/CRLF ModelScoreSubject -> 400 Bad Request
        using MultipartFormDataContent whitespaceSubjectForm = TestMediaHelper.BuildViolationIngestForm(
            eventId: Guid.NewGuid(),
            cameraId: camA.Id,
            violationType: ViolationType.NoHelmet,
            occurredAtUtc: DateTime.UtcNow,
            imageBytes: pngBytes,
            modelScore: 0.91,
            modelScoreSubject: " \t\r\n ");

        HttpResponseMessage whitespaceResp = await aiClient.PostAsync("/api/ingest/violations", whitespaceSubjectForm);
        Assert.Equal(HttpStatusCode.BadRequest, whitespaceResp.StatusCode);

        // 3. DangerZoneEntry with non-null ModelScore -> 400 Bad Request
        using MultipartFormDataContent scoreOnZoneEntryForm = TestMediaHelper.BuildViolationIngestForm(
            eventId: Guid.NewGuid(),
            cameraId: camA.Id,
            violationType: ViolationType.DangerZoneEntry,
            occurredAtUtc: DateTime.UtcNow,
            imageBytes: pngBytes,
            dangerZoneId: zoneOnCamA.Id,
            modelScore: 0.88,
            modelScoreSubject: "person");

        HttpResponseMessage scoreOnZoneResp = await aiClient.PostAsync("/api/ingest/violations", scoreOnZoneEntryForm);
        Assert.Equal(HttpStatusCode.BadRequest, scoreOnZoneResp.StatusCode);
    }

    private static async Task AssertInvalidPolygonAsync(
        HttpClient adminClient,
        Guid cameraId,
        string name,
        IReadOnlyList<PolygonPointDto> polygon)
    {
        HttpResponseMessage resp = await adminClient.PostAsJsonAsync(
            $"/api/cameras/{cameraId}/danger-zones",
            new CreateDangerZoneRequest(cameraId, name, polygon));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);

        ValidationProblemDetails? problem = await resp.Content.ReadFromJsonAsync<ValidationProblemDetails>(
            TestMediaHelper.ApiJsonOptions);
        Assert.NotNull(problem);
        Assert.Equal(400, problem.Status);
        Assert.NotEmpty(problem.Errors);
    }
}
