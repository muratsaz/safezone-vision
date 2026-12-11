using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;
using SafeZoneVision.Application.Contracts.Cameras;
using SafeZoneVision.Application.Contracts.DangerZones;
using SafeZoneVision.Application.Contracts.ServiceApiKeys;
using SafeZoneVision.Application.Contracts.Sites;
using SafeZoneVision.Application.Contracts.Users;
using SafeZoneVision.Application.Contracts.Violations;
using SafeZoneVision.Domain.Enums;
using SafeZoneVision.IntegrationTests.Infrastructure;
using Xunit;

namespace SafeZoneVision.IntegrationTests;

[Collection(SafeZoneTestCollection.Name)]
public sealed class RbacIntegrationTests
{
    private readonly SafeZoneApiFactory _factory;

    public RbacIntegrationTests(SafeZoneApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AnonymousRequests_ToProtectedEndpointsAndHub_Return401Unauthorized()
    {
        using HttpClient anonClient = _factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/sites")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync("/api/violations")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync($"/api/violations/{Guid.NewGuid()}/evidence")).StatusCode);

        // Direct negotiate call to SignalR hub without token -> 401
        HttpResponseMessage negotiateResp = await anonClient.PostAsync("/hubs/violations/negotiate?negotiateVersion=1", content: null);
        Assert.Equal(HttpStatusCode.Unauthorized, negotiateResp.StatusCode);

        // SignalR HubConnection without token fails with 401
        await using HubConnection anonHub = _factory.CreateSignalRConnection(accessToken: null);
        HttpRequestException ex = await Assert.ThrowsAsync<HttpRequestException>(() => anonHub.StartAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
    }

    [Fact]
    public async Task RbacEnforcement_AndRtspCredentialMasking_WorkCorrectly()
    {
        (HttpClient adminClient, _) = await _factory.CreateAuthenticatedClientAsync(
            SafeZoneApiFactory.AdminEmail, SafeZoneApiFactory.AdminPassword);
        (HttpClient officerClient, _) = await _factory.CreateAuthenticatedClientAsync(
            SafeZoneApiFactory.SafetyOfficerEmail, SafeZoneApiFactory.SafetyOfficerPassword);
        (HttpClient viewerClient, _) = await _factory.CreateAuthenticatedClientAsync(
            SafeZoneApiFactory.ViewerEmail, SafeZoneApiFactory.ViewerPassword);

        using var _a = adminClient;
        using var _o = officerClient;
        using var _v = viewerClient;

        // 1. Admin creates Site -> 201
        HttpResponseMessage siteResp = await adminClient.PostAsJsonAsync(
            "/api/sites",
            new CreateSiteRequest($"RBAC Site {Guid.NewGuid():N}"));
        Assert.Equal(HttpStatusCode.Created, siteResp.StatusCode);
        SiteDto site = (await siteResp.Content.ReadFromJsonAsync<SiteDto>(TestMediaHelper.ApiJsonOptions))!;

        // 2. Admin creates Camera with RTSP credentials -> 201 and credentials masked
        const string rawRtspUri = "rtsp://camadmin:SuperSecretPass99@10.20.30.40:554/stream1";
        HttpResponseMessage camResp = await adminClient.PostAsJsonAsync(
            "/api/cameras",
            new CreateCameraRequest(site.Id, $"RBAC Cam {Guid.NewGuid():N}", CameraSourceType.Rtsp, rawRtspUri));
        Assert.Equal(HttpStatusCode.Created, camResp.StatusCode);
        CameraDto camera = (await camResp.Content.ReadFromJsonAsync<CameraDto>(TestMediaHelper.ApiJsonOptions))!;

        Assert.Contains("***:***@", camera.MaskedSourceUri, StringComparison.Ordinal);
        Assert.DoesNotContain("camadmin", camera.MaskedSourceUri, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SuperSecretPass99", camera.MaskedSourceUri, StringComparison.OrdinalIgnoreCase);

        // Verify GET /api/cameras/{id} also masks credentials
        CameraDto? fetchedCam = await viewerClient.GetFromJsonAsync<CameraDto>(
            $"/api/cameras/{camera.Id}", TestMediaHelper.ApiJsonOptions);
        Assert.NotNull(fetchedCam);
        Assert.Contains("***:***@", fetchedCam.MaskedSourceUri, StringComparison.Ordinal);
        Assert.DoesNotContain("SuperSecretPass99", fetchedCam.MaskedSourceUri, StringComparison.OrdinalIgnoreCase);

        // 3. Admin creates DangerZone -> 201
        HttpResponseMessage zoneResp = await adminClient.PostAsJsonAsync(
            $"/api/cameras/{camera.Id}/danger-zones",
            new CreateDangerZoneRequest(
                camera.Id,
                "RBAC Zone",
                [
                    new PolygonPointDto(0.1, 0.1),
                    new PolygonPointDto(0.9, 0.1),
                    new PolygonPointDto(0.9, 0.9),
                    new PolygonPointDto(0.1, 0.9)
                ]));
        Assert.Equal(HttpStatusCode.Created, zoneResp.StatusCode);

        // 4. Admin creates User -> 201
        HttpResponseMessage userResp = await adminClient.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest($"rbac.user.{Guid.NewGuid():N}@safezone.local", "RBAC Created User", "StrongPass!2026", ["Viewer"]));
        Assert.Equal(HttpStatusCode.Created, userResp.StatusCode);

        // 5. Ingest a violation so Viewer can read violations & evidence and attempt review
        HttpResponseMessage keyResp = await adminClient.PostAsJsonAsync(
            "/api/service-api-keys",
            new CreateServiceApiKeyRequest($"RBAC Key {Guid.NewGuid():N}", CameraIds: [camera.Id]));
        Assert.Equal(HttpStatusCode.Created, keyResp.StatusCode);
        CreateServiceApiKeyResponse createdKey = (await keyResp.Content.ReadFromJsonAsync<CreateServiceApiKeyResponse>(TestMediaHelper.ApiJsonOptions))!;

        using HttpClient aiClient = _factory.CreateClient();
        aiClient.DefaultRequestHeaders.Add("X-API-Key", createdKey.ApiKey);
        byte[] pngBytes = TestMediaHelper.CreateValidPngBytes();
        using MultipartFormDataContent form = TestMediaHelper.BuildViolationIngestForm(
            eventId: Guid.NewGuid(),
            cameraId: camera.Id,
            violationType: ViolationType.NoHelmet,
            occurredAtUtc: DateTime.UtcNow,
            imageBytes: pngBytes,
            modelScore: 0.92,
            modelScoreSubject: "helmet_absent");

        HttpResponseMessage ingestResp = await aiClient.PostAsync("/api/ingest/violations", form);
        Assert.Equal(HttpStatusCode.Created, ingestResp.StatusCode);
        ViolationEventDto violation = (await ingestResp.Content.ReadFromJsonAsync<ViolationEventDto>(TestMediaHelper.ApiJsonOptions))!;

        // 6. Viewer attempting writes -> 403 Forbidden
        HttpResponseMessage viewerCreateSite = await viewerClient.PostAsJsonAsync(
            "/api/sites",
            new CreateSiteRequest("Forbidden Site"));
        Assert.Equal(HttpStatusCode.Forbidden, viewerCreateSite.StatusCode);

        HttpResponseMessage viewerReview = await viewerClient.PatchAsJsonAsync(
            $"/api/violations/{violation.Id}/review",
            new ReviewViolationRequest(ViolationStatus.Reviewed, "Viewer cannot review"));
        Assert.Equal(HttpStatusCode.Forbidden, viewerReview.StatusCode);

        // 7. SafetyOfficer attempting Admin-only write -> 403 Forbidden
        HttpResponseMessage officerCreateSite = await officerClient.PostAsJsonAsync(
            "/api/sites",
            new CreateSiteRequest("Officer Forbidden Site"));
        Assert.Equal(HttpStatusCode.Forbidden, officerCreateSite.StatusCode);

        // 8. Viewer reading sites, violations, and evidence -> 200 OK
        Assert.Equal(HttpStatusCode.OK, (await viewerClient.GetAsync("/api/sites")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewerClient.GetAsync("/api/violations")).StatusCode);

        HttpResponseMessage evidenceResp = await viewerClient.GetAsync($"/api/violations/{violation.Id}/evidence");
        Assert.Equal(HttpStatusCode.OK, evidenceResp.StatusCode);
        Assert.Equal("image/png", evidenceResp.Content.Headers.ContentType?.MediaType);
        byte[] downloadedBytes = await evidenceResp.Content.ReadAsByteArrayAsync();
        Assert.Equal(pngBytes, downloadedBytes);
    }
}
