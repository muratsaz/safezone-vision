using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using SafeZoneVision.Application.Contracts.Cameras;
using SafeZoneVision.Application.Contracts.ServiceApiKeys;
using SafeZoneVision.Application.Contracts.Sites;
using SafeZoneVision.Domain.Enums;
using SafeZoneVision.IntegrationTests.Infrastructure;
using Xunit;

namespace SafeZoneVision.IntegrationTests;

[Collection(SafeZoneTestCollection.Name)]
public sealed class ServiceApiKeyScopeTests
{
    private readonly SafeZoneApiFactory _factory;

    public ServiceApiKeyScopeTests(SafeZoneApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task CameraScopedApiKey_AllowsCameraA_ForbidsCameraB_NeverExposesRawKeyOrHash_AndRejectsUserJwtOnIngest()
    {
        (HttpClient adminClient, _) = await _factory.CreateAuthenticatedClientAsync(
            SafeZoneApiFactory.AdminEmail, SafeZoneApiFactory.AdminPassword);
        using var _admin = adminClient;

        SiteDto site = (await (await adminClient.PostAsJsonAsync(
            "/api/sites", new CreateSiteRequest($"Scope Site {Guid.NewGuid():N}")))
            .Content.ReadFromJsonAsync<SiteDto>(TestMediaHelper.ApiJsonOptions))!;

        CameraDto camA = (await (await adminClient.PostAsJsonAsync(
            "/api/cameras", new CreateCameraRequest(site.Id, "Scope Cam A", CameraSourceType.VideoFile, "samples/scope-a.mp4")))
            .Content.ReadFromJsonAsync<CameraDto>(TestMediaHelper.ApiJsonOptions))!;

        CameraDto camB = (await (await adminClient.PostAsJsonAsync(
            "/api/cameras", new CreateCameraRequest(site.Id, "Scope Cam B", CameraSourceType.VideoFile, "samples/scope-b.mp4")))
            .Content.ReadFromJsonAsync<CameraDto>(TestMediaHelper.ApiJsonOptions))!;

        // 1. Admin creates ServiceApiKey scoped ONLY to Camera A
        HttpResponseMessage createKeyResp = await adminClient.PostAsJsonAsync(
            "/api/service-api-keys",
            new CreateServiceApiKeyRequest($"Worker CamA Only {Guid.NewGuid():N}", CameraIds: [camA.Id]));

        Assert.Equal(HttpStatusCode.Created, createKeyResp.StatusCode);
        CreateServiceApiKeyResponse createdKey = (await createKeyResp.Content.ReadFromJsonAsync<CreateServiceApiKeyResponse>(
            TestMediaHelper.ApiJsonOptions))!;

        Assert.StartsWith("szk_", createdKey.ApiKey, StringComparison.Ordinal);
        Assert.Equal([camA.Id], createdKey.Key.CameraIds);

        // 2. GET /api/service-api-keys never exposes raw key or SHA-256 hash
        string expectedHashHex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(createdKey.ApiKey)));
        HttpResponseMessage listResp = await adminClient.GetAsync("/api/service-api-keys");
        Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
        string listJson = await listResp.Content.ReadAsStringAsync();

        Assert.DoesNotContain(createdKey.ApiKey, listJson, StringComparison.Ordinal);
        Assert.DoesNotContain(expectedHashHex, listJson, StringComparison.OrdinalIgnoreCase);

        // 3. AI service sends violation for Camera A with X-API-Key -> 201 Created
        using HttpClient aiClient = _factory.CreateClient();
        aiClient.DefaultRequestHeaders.Add("X-API-Key", createdKey.ApiKey);
        byte[] jpegBytes = TestMediaHelper.CreateValidJpegBytes();

        using MultipartFormDataContent camAForm = TestMediaHelper.BuildViolationIngestForm(
            eventId: Guid.NewGuid(),
            cameraId: camA.Id,
            violationType: ViolationType.NoVest,
            occurredAtUtc: DateTime.UtcNow,
            imageBytes: jpegBytes,
            contentType: "image/jpeg",
            fileName: "cam-a.jpg",
            modelScore: 0.87,
            modelScoreSubject: "vest_absent");

        HttpResponseMessage camAResp = await aiClient.PostAsync("/api/ingest/violations", camAForm);
        Assert.Equal(HttpStatusCode.Created, camAResp.StatusCode);

        // 4. AI service sends violation for Camera B with the SAME X-API-Key -> 403 Forbidden (ProblemDetails)
        using MultipartFormDataContent camBForm = TestMediaHelper.BuildViolationIngestForm(
            eventId: Guid.NewGuid(),
            cameraId: camB.Id,
            violationType: ViolationType.NoVest,
            occurredAtUtc: DateTime.UtcNow,
            imageBytes: jpegBytes,
            contentType: "image/jpeg",
            fileName: "cam-b.jpg",
            modelScore: 0.87,
            modelScoreSubject: "vest_absent");

        HttpResponseMessage camBResp = await aiClient.PostAsync("/api/ingest/violations", camBForm);
        Assert.Equal(HttpStatusCode.Forbidden, camBResp.StatusCode);
        ProblemDetails? forbiddenProblem = await camBResp.Content.ReadFromJsonAsync<ProblemDetails>(TestMediaHelper.ApiJsonOptions);
        Assert.NotNull(forbiddenProblem);
        Assert.Equal(403, forbiddenProblem.Status);

        // 5. User JWT calling /api/ingest/violations -> 401 or 403 rejected
        using MultipartFormDataContent jwtForm = TestMediaHelper.BuildViolationIngestForm(
            eventId: Guid.NewGuid(),
            cameraId: camA.Id,
            violationType: ViolationType.NoHelmet,
            occurredAtUtc: DateTime.UtcNow,
            imageBytes: jpegBytes,
            contentType: "image/jpeg",
            fileName: "jwt-attempt.jpg",
            modelScore: 0.90,
            modelScoreSubject: "helmet_absent");

        HttpResponseMessage jwtIngestResp = await adminClient.PostAsync("/api/ingest/violations", jwtForm);
        Assert.True(
            jwtIngestResp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
            $"Expected 401 or 403 when calling /api/ingest/violations with user JWT, got {(int)jwtIngestResp.StatusCode}.");
    }
}
