using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;
using SafeZoneVision.Application.Contracts.Auth;
using SafeZoneVision.Application.Contracts.Cameras;
using SafeZoneVision.Application.Contracts.DangerZones;
using SafeZoneVision.Application.Contracts.ServiceApiKeys;
using SafeZoneVision.Application.Contracts.Sites;
using SafeZoneVision.Application.Contracts.Violations;
using SafeZoneVision.Domain.Enums;
using SafeZoneVision.IntegrationTests.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace SafeZoneVision.IntegrationTests;

[Collection(SafeZoneTestCollection.Name)]
public sealed class EndToEndWorkflowTests
{
    private readonly SafeZoneApiFactory _factory;
    private readonly ITestOutputHelper _output;

    public EndToEndWorkflowTests(SafeZoneApiFactory factory, ITestOutputHelper output)
    {
        _factory = factory;
        _output = output;
    }

    [Fact]
    public async Task FullEndToEnd_AiIngest_SignalR_OfficerReview_Summary_CameraSoftDelete_ArchiveAndEvidenceRead()
    {
        // Step 1: Authenticate Admin, SafetyOfficer, and Viewer
        (HttpClient adminClient, _) = await _factory.CreateAuthenticatedClientAsync(
            SafeZoneApiFactory.AdminEmail, SafeZoneApiFactory.AdminPassword);
        (HttpClient officerClient, AuthResponse officerAuth) = await _factory.CreateAuthenticatedClientAsync(
            SafeZoneApiFactory.SafetyOfficerEmail, SafeZoneApiFactory.SafetyOfficerPassword);
        (HttpClient viewerClient, _) = await _factory.CreateAuthenticatedClientAsync(
            SafeZoneApiFactory.ViewerEmail, SafeZoneApiFactory.ViewerPassword);

        using var _a = adminClient;
        using var _o = officerClient;
        using var _v = viewerClient;

        _output.WriteLine($"[E2E-1] SafetyOfficer logged in: UserId={officerAuth.User.Id}, Email={officerAuth.User.Email}");

        // Step 2: Admin creates dedicated Site, Camera, DangerZone, and Camera-scoped ServiceApiKey
        string suffix = Guid.NewGuid().ToString("N")[..8];
        SiteDto site = (await (await adminClient.PostAsJsonAsync(
            "/api/sites", new CreateSiteRequest($"E2E Montaj Holü {suffix}")))
            .Content.ReadFromJsonAsync<SiteDto>(TestMediaHelper.ApiJsonOptions))!;

        CameraDto camera = (await (await adminClient.PostAsJsonAsync(
            "/api/cameras", new CreateCameraRequest(site.Id, $"E2E Pres Hattı Kamerası {suffix}", CameraSourceType.VideoFile, "samples/e2e-press.mp4")))
            .Content.ReadFromJsonAsync<CameraDto>(TestMediaHelper.ApiJsonOptions))!;

        DangerZoneDto dangerZone = (await (await adminClient.PostAsJsonAsync(
            $"/api/cameras/{camera.Id}/danger-zones",
            new CreateDangerZoneRequest(
                camera.Id,
                $"E2E Pres Yasak Alanı {suffix}",
                [
                    new PolygonPointDto(0.2, 0.3),
                    new PolygonPointDto(0.8, 0.3),
                    new PolygonPointDto(0.85, 0.9),
                    new PolygonPointDto(0.15, 0.9)
                ])))
            .Content.ReadFromJsonAsync<DangerZoneDto>(TestMediaHelper.ApiJsonOptions))!;

        CreateServiceApiKeyResponse serviceKey = (await (await adminClient.PostAsJsonAsync(
            "/api/service-api-keys",
            new CreateServiceApiKeyRequest($"E2E Worker Key {suffix}", CameraIds: [camera.Id])))
            .Content.ReadFromJsonAsync<CreateServiceApiKeyResponse>(TestMediaHelper.ApiJsonOptions))!;

        _output.WriteLine($"[E2E-2] Provisioned Site={site.Id}, Camera={camera.Id} ('{camera.Name}'), DangerZone={dangerZone.Id} ('{dangerZone.Name}')");

        // Step 3: SafetyOfficer connects to /hubs/violations
        var receivedEvents = new ConcurrentBag<ViolationEventDto>();
        await using HubConnection hubConnection = _factory.CreateSignalRConnection(officerAuth.AccessToken);
        hubConnection.On<ViolationEventDto>("ViolationCreated", dto => receivedEvents.Add(dto));
        await hubConnection.StartAsync();

        _output.WriteLine($"[E2E-3] SafetyOfficer connected to /hubs/violations (State={hubConnection.State})");

        // Step 4: AI service ingests DangerZoneEntry with PNG evidence -> 201 Created
        Guid eventId = Guid.NewGuid();
        DateTime occurredAtUtc = DateTime.UtcNow;
        byte[] pngBytes = TestMediaHelper.CreateValidPngBytes();

        using HttpClient aiClient = _factory.CreateClient();
        aiClient.DefaultRequestHeaders.Add("X-API-Key", serviceKey.ApiKey);

        using MultipartFormDataContent ingestForm = TestMediaHelper.BuildViolationIngestForm(
            eventId: eventId,
            cameraId: camera.Id,
            violationType: ViolationType.DangerZoneEntry,
            occurredAtUtc: occurredAtUtc,
            imageBytes: pngBytes,
            dangerZoneId: dangerZone.Id,
            trackId: "trk-e2e-42");

        HttpResponseMessage ingestResp = await aiClient.PostAsync("/api/ingest/violations", ingestForm);
        Assert.Equal(HttpStatusCode.Created, ingestResp.StatusCode);
        ViolationEventDto ingested = (await ingestResp.Content.ReadFromJsonAsync<ViolationEventDto>(TestMediaHelper.ApiJsonOptions))!;
        Assert.Equal(eventId, ingested.EventId);
        Assert.Equal(ViolationStatus.New, ingested.Status);

        _output.WriteLine($"[E2E-4] AI Ingested Violation: Id={ingested.Id}, EventId={ingested.EventId}, Status={ingested.Status}");

        // Step 5: SafetyOfficer receives live SignalR ViolationCreated event
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!receivedEvents.Any(e => e.EventId == eventId) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        ViolationEventDto? liveEvent = receivedEvents.FirstOrDefault(e => e.EventId == eventId);
        Assert.NotNull(liveEvent);
        Assert.Equal(eventId, liveEvent.EventId);
        Assert.Equal(camera.Name, liveEvent.CameraName);
        Assert.Equal(dangerZone.Name, liveEvent.DangerZoneName);

        _output.WriteLine($"[E2E-5] Live SignalR ViolationCreated received: EventId={liveEvent.EventId}, CameraName='{liveEvent.CameraName}', DangerZoneName='{liveEvent.DangerZoneName}'");

        // Step 6: SafetyOfficer reviews & closes violation via PATCH /api/violations/{id}/review
        const string reviewNotes = "Baret teslim edildi ve çalışan uyarıldı.";
        HttpResponseMessage reviewResp = await officerClient.PatchAsJsonAsync(
            $"/api/violations/{ingested.Id}/review",
            new ReviewViolationRequest(ViolationStatus.Resolved, reviewNotes));

        Assert.Equal(HttpStatusCode.OK, reviewResp.StatusCode);
        ViolationEventDto reviewed = (await reviewResp.Content.ReadFromJsonAsync<ViolationEventDto>(TestMediaHelper.ApiJsonOptions))!;
        Assert.Equal(ViolationStatus.Resolved, reviewed.Status);
        Assert.Equal(reviewNotes, reviewed.ReviewNotes);
        Assert.Equal(officerAuth.User.Id, reviewed.ReviewedByUserId);
        Assert.NotNull(reviewed.ReviewedAtUtc);

        _output.WriteLine($"[E2E-6] Reviewed Violation: Status={reviewed.Status}, ReviewedByUserId={reviewed.ReviewedByUserId}, ReviewedAtUtc={reviewed.ReviewedAtUtc:O}");

        // Step 7: Verify summary endpoints include this violation
        List<CameraViolationSummaryDto>? byCamera = await officerClient.GetFromJsonAsync<List<CameraViolationSummaryDto>>(
            "/api/violations/summary/by-camera", TestMediaHelper.ApiJsonOptions);
        Assert.NotNull(byCamera);
        CameraViolationSummaryDto? camSummary = byCamera.FirstOrDefault(s => s.CameraId == camera.Id);
        Assert.NotNull(camSummary);
        Assert.Equal(1, camSummary.TotalCount);
        Assert.Equal(1, camSummary.ResolvedCount);

        List<ViolationTrendBucketDto>? trends = await officerClient.GetFromJsonAsync<List<ViolationTrendBucketDto>>(
            "/api/violations/summary/trends?granularity=daily", TestMediaHelper.ApiJsonOptions);
        Assert.NotNull(trends);
        DateTime expectedDayUtc = DateTime.SpecifyKind(occurredAtUtc.Date, DateTimeKind.Utc);
        ViolationTrendBucketDto? dayBucket = trends.FirstOrDefault(b => b.BucketStartUtc == expectedDayUtc);
        Assert.NotNull(dayBucket);
        Assert.True(dayBucket.DangerZoneEntryCount >= 1);

        _output.WriteLine($"[E2E-7] Summary verified: ByCamera Total={camSummary.TotalCount}/Resolved={camSummary.ResolvedCount}, DailyTrend Bucket={dayBucket.BucketStartUtc:yyyy-MM-dd} DangerZoneEntryCount={dayBucket.DangerZoneEntryCount}");

        // Step 8: Admin soft-deletes the camera -> disappears from GET /api/cameras
        HttpResponseMessage deleteCamResp = await adminClient.DeleteAsync($"/api/cameras/{camera.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteCamResp.StatusCode);

        List<CameraDto>? activeCameras = await officerClient.GetFromJsonAsync<List<CameraDto>>(
            "/api/cameras?includeInactive=true", TestMediaHelper.ApiJsonOptions);
        Assert.NotNull(activeCameras);
        Assert.DoesNotContain(activeCameras, c => c.Id == camera.Id);

        _output.WriteLine($"[E2E-8] Camera {camera.Id} soft-deleted and absent from GET /api/cameras");

        // Step 9: SafetyOfficer & Viewer still read archived violation & download exact evidence bytes
        foreach ((string roleLabel, HttpClient readerClient) in new[] { ("SafetyOfficer", officerClient), ("Viewer", viewerClient) })
        {
            PagedResult<ViolationEventDto>? listResult = await readerClient.GetFromJsonAsync<PagedResult<ViolationEventDto>>(
                $"/api/violations?cameraId={camera.Id}", TestMediaHelper.ApiJsonOptions);
            Assert.NotNull(listResult);
            Assert.Contains(listResult.Items, v => v.Id == ingested.Id && v.CameraIsDeleted);

            ViolationEventDto? detail = await readerClient.GetFromJsonAsync<ViolationEventDto>(
                $"/api/violations/{ingested.Id}", TestMediaHelper.ApiJsonOptions);
            Assert.NotNull(detail);
            Assert.Equal(camera.Name, detail.CameraName);
            Assert.True(detail.CameraIsDeleted);
            Assert.Equal(dangerZone.Name, detail.DangerZoneName);
            Assert.Equal(ViolationStatus.Resolved, detail.Status);

            HttpResponseMessage evidenceResp = await readerClient.GetAsync($"/api/violations/{ingested.Id}/evidence");
            Assert.Equal(HttpStatusCode.OK, evidenceResp.StatusCode);
            Assert.Equal("image/png", evidenceResp.Content.Headers.ContentType?.MediaType);
            byte[] downloaded = await evidenceResp.Content.ReadAsByteArrayAsync();
            Assert.Equal(pngBytes, downloaded);

            _output.WriteLine($"[E2E-9] {roleLabel} archive read + evidence download OK: CameraName='{detail.CameraName}', CameraIsDeleted={detail.CameraIsDeleted}, Bytes={downloaded.Length}");
        }
    }
}
