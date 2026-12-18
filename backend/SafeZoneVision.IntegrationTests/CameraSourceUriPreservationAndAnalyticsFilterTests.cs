using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SafeZoneVision.Application.Contracts.Cameras;
using SafeZoneVision.Application.Contracts.ServiceApiKeys;
using SafeZoneVision.Application.Contracts.Sites;
using SafeZoneVision.Application.Contracts.Violations;
using SafeZoneVision.Domain.Enums;
using SafeZoneVision.Infrastructure.Persistence;
using SafeZoneVision.IntegrationTests.Infrastructure;
using Xunit;

namespace SafeZoneVision.IntegrationTests;

[Collection(SafeZoneTestCollection.Name)]
public sealed class CameraSourceUriPreservationAndAnalyticsFilterTests
{
    private readonly SafeZoneApiFactory _factory;

    public CameraSourceUriPreservationAndAnalyticsFilterTests(SafeZoneApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task CameraMetadataUpdates_PreserveRtspSourceUri_RejectMaskedOverwrite_AndAllowExplicitChange()
    {
        var (client, _) = await _factory.CreateAuthenticatedClientAsync(SafeZoneApiFactory.AdminEmail, SafeZoneApiFactory.AdminPassword);
        using (client)
        {
            var siteResp = await client.PostAsJsonAsync("/api/sites", new CreateSiteRequest($"RTSP Koruma Tesisi {Guid.NewGuid():N}"[..32], true));
            siteResp.EnsureSuccessStatusCode();
            SiteDto site = (await siteResp.Content.ReadFromJsonAsync<SiteDto>(TestMediaHelper.ApiJsonOptions))!;

            string initialSecretUri = $"rtsp://camuser:SuperSecretPass_{Guid.NewGuid():N}@10.20.30.40:554/stream1";
            var createResp = await client.PostAsJsonAsync("/api/cameras", new CreateCameraRequest(
                site.Id,
                "RTSP Koruma Kamerası",
                CameraSourceType.Rtsp,
                initialSecretUri,
                true));
            Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
            CameraDto created = (await createResp.Content.ReadFromJsonAsync<CameraDto>(TestMediaHelper.ApiJsonOptions))!;
            Assert.Equal("rtsp://***:***@10.20.30.40:554/stream1", created.MaskedSourceUri);
            Assert.DoesNotContain("SuperSecretPass", created.MaskedSourceUri);

            async Task<string> ReadStoredSourceUriAsync()
            {
                using IServiceScope scope = _factory.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<SafeZoneDbContext>();
                return await db.Cameras.AsNoTracking().Where(c => c.Id == created.Id).Select(c => c.SourceUri).SingleAsync();
            }

            // 1. Deactivate camera with SourceUri = null -> stored RTSP URI preserved
            var deactivateResp = await client.PutAsJsonAsync($"/api/cameras/{created.Id}", new UpdateCameraRequest(
                site.Id, created.Name, CameraSourceType.Rtsp, null, false));
            Assert.Equal(HttpStatusCode.OK, deactivateResp.StatusCode);
            Assert.Equal(initialSecretUri, await ReadStoredSourceUriAsync());

            // 2. Reactivate camera with SourceUri = null -> stored RTSP URI preserved
            var reactivateResp = await client.PutAsJsonAsync($"/api/cameras/{created.Id}", new UpdateCameraRequest(
                site.Id, created.Name, CameraSourceType.Rtsp, null, true));
            Assert.Equal(HttpStatusCode.OK, reactivateResp.StatusCode);
            Assert.Equal(initialSecretUri, await ReadStoredSourceUriAsync());

            // 3. Rename camera with SourceUri = null -> stored RTSP URI preserved
            var renameResp = await client.PutAsJsonAsync($"/api/cameras/{created.Id}", new UpdateCameraRequest(
                site.Id, "RTSP Yeniden Adlandırıldı", CameraSourceType.Rtsp, null, true));
            Assert.Equal(HttpStatusCode.OK, renameResp.StatusCode);
            CameraDto renamed = (await renameResp.Content.ReadFromJsonAsync<CameraDto>(TestMediaHelper.ApiJsonOptions))!;
            Assert.Equal("RTSP Yeniden Adlandırıldı", renamed.Name);
            Assert.Equal("rtsp://***:***@10.20.30.40:554/stream1", renamed.MaskedSourceUri);
            Assert.Equal(initialSecretUri, await ReadStoredSourceUriAsync());

            // 4. Attempting to send masked URI back must be rejected with 400 and never overwrite DB
            var maskedOverwriteResp = await client.PutAsJsonAsync($"/api/cameras/{created.Id}", new UpdateCameraRequest(
                site.Id, "RTSP Yeniden Adlandırıldı", CameraSourceType.Rtsp, created.MaskedSourceUri, true));
            Assert.Equal(HttpStatusCode.BadRequest, maskedOverwriteResp.StatusCode);
            Assert.Equal(initialSecretUri, await ReadStoredSourceUriAsync());

            // 5. Explicit new RTSP URI updates DB and returns masked version
            string updatedSecretUri = $"rtsp://newuser:NewSecretPass_{Guid.NewGuid():N}@10.20.30.99:554/stream2";
            var explicitChangeResp = await client.PutAsJsonAsync($"/api/cameras/{created.Id}", new UpdateCameraRequest(
                site.Id, "RTSP Yeniden Adlandırıldı", CameraSourceType.Rtsp, updatedSecretUri, true));
            Assert.Equal(HttpStatusCode.OK, explicitChangeResp.StatusCode);
            CameraDto updated = (await explicitChangeResp.Content.ReadFromJsonAsync<CameraDto>(TestMediaHelper.ApiJsonOptions))!;
            Assert.Equal("rtsp://***:***@10.20.30.99:554/stream2", updated.MaskedSourceUri);
            Assert.DoesNotContain("NewSecretPass", updated.MaskedSourceUri);
            Assert.Equal(updatedSecretUri, await ReadStoredSourceUriAsync());
        }
    }

    [Fact]
    public async Task AnalyticsSummaryEndpoints_MatchFilteredViolationCountsAcrossTwoCamerasAndTypes()
    {
        var (client, _) = await _factory.CreateAuthenticatedClientAsync(SafeZoneApiFactory.AdminEmail, SafeZoneApiFactory.AdminPassword);
        using (client)
        {
            var siteResp = await client.PostAsJsonAsync("/api/sites", new CreateSiteRequest($"Analitik Filtre Tesisi {Guid.NewGuid():N}"[..32], true));
            siteResp.EnsureSuccessStatusCode();
            SiteDto site = (await siteResp.Content.ReadFromJsonAsync<SiteDto>(TestMediaHelper.ApiJsonOptions))!;

            var camAResp = await client.PostAsJsonAsync("/api/cameras", new CreateCameraRequest(site.Id, "Analitik Kamera A", CameraSourceType.VideoFile, "samples/a.mp4", true));
            var camBResp = await client.PostAsJsonAsync("/api/cameras", new CreateCameraRequest(site.Id, "Analitik Kamera B", CameraSourceType.VideoFile, "samples/b.mp4", true));
            CameraDto camA = (await camAResp.Content.ReadFromJsonAsync<CameraDto>(TestMediaHelper.ApiJsonOptions))!;
            CameraDto camB = (await camBResp.Content.ReadFromJsonAsync<CameraDto>(TestMediaHelper.ApiJsonOptions))!;

            var keyResp = await client.PostAsJsonAsync("/api/service-api-keys", new CreateServiceApiKeyRequest(
                $"AnalyticsKey-{Guid.NewGuid():N}"[..24],
                ExpiresAtUtc: null,
                CameraIds: new[] { camA.Id, camB.Id }));
            keyResp.EnsureSuccessStatusCode();
            CreateServiceApiKeyResponse createdKey = (await keyResp.Content.ReadFromJsonAsync<CreateServiceApiKeyResponse>(TestMediaHelper.ApiJsonOptions))!;

            using HttpClient aiClient = _factory.CreateClient();
            aiClient.DefaultRequestHeaders.Add("X-API-Key", createdKey.ApiKey);

            async Task IngestAsync(Guid cameraId, ViolationType type, double score, string subject)
            {
                using var form = new MultipartFormDataContent();
                form.Add(new StringContent(Guid.NewGuid().ToString()), "eventId");
                form.Add(new StringContent(cameraId.ToString()), "cameraId");
                form.Add(new StringContent("track-analytics"), "trackId");
                form.Add(new StringContent(type.ToString()), "violationType");
                form.Add(new StringContent(DateTime.UtcNow.ToString("O")), "occurredAtUtc");
                form.Add(new StringContent(score.ToString(System.Globalization.CultureInfo.InvariantCulture)), "modelScore");
                form.Add(new StringContent(subject), "modelScoreSubject");
                var imgContent = new ByteArrayContent(TestMediaHelper.CreateValidPngBytes());
                imgContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
                form.Add(imgContent, "evidenceImage", "evidence.png");
                var resp = await aiClient.PostAsync("/api/ingest/violations", form);
                Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
            }

            // Cam A: 2 NoHelmet, 1 NoVest
            await IngestAsync(camA.Id, ViolationType.NoHelmet, 0.90, "person_head_NO-Hardhat");
            await IngestAsync(camA.Id, ViolationType.NoHelmet, 0.85, "person_head_NO-Hardhat");
            await IngestAsync(camA.Id, ViolationType.NoVest, 0.88, "person_torso_NO-Safety Vest");

            // Cam B: 1 NoHelmet, 2 NoVest
            await IngestAsync(camB.Id, ViolationType.NoHelmet, 0.82, "person_head_NO-Hardhat");
            await IngestAsync(camB.Id, ViolationType.NoVest, 0.79, "person_torso_NO-Safety Vest");
            await IngestAsync(camB.Id, ViolationType.NoVest, 0.81, "person_torso_NO-Safety Vest");

            // Filter: siteId + violationType=NoHelmet -> expects total 3 (Cam A: 2, Cam B: 1)
            var pagedNoHelmet = await client.GetFromJsonAsync<PagedResult<ViolationEventDto>>(
                $"/api/violations?siteId={site.Id}&violationType=NoHelmet&page=1&pageSize=100", TestMediaHelper.ApiJsonOptions);
            var trendsNoHelmet = await client.GetFromJsonAsync<List<ViolationTrendBucketDto>>(
                $"/api/violations/summary/trends?siteId={site.Id}&violationType=NoHelmet&granularity=daily", TestMediaHelper.ApiJsonOptions);
            var byCamNoHelmet = await client.GetFromJsonAsync<List<CameraViolationSummaryDto>>(
                $"/api/violations/summary/by-camera?siteId={site.Id}&violationType=NoHelmet", TestMediaHelper.ApiJsonOptions);

            Assert.Equal(3, pagedNoHelmet!.TotalCount);
            Assert.Equal(3, trendsNoHelmet!.Sum(b => b.TotalCount));
            Assert.Equal(3, trendsNoHelmet!.Sum(b => b.NoHelmetCount));
            Assert.Equal(0, trendsNoHelmet!.Sum(b => b.NoVestCount));
            Assert.Equal(3, byCamNoHelmet!.Sum(c => c.TotalCount));
            Assert.Equal(2, byCamNoHelmet!.Single(c => c.CameraId == camA.Id).TotalCount);
            Assert.Equal(1, byCamNoHelmet!.Single(c => c.CameraId == camB.Id).TotalCount);

            // Filter: cameraId=camB + violationType=NoVest -> expects total 2
            var pagedCamBVest = await client.GetFromJsonAsync<PagedResult<ViolationEventDto>>(
                $"/api/violations?siteId={site.Id}&cameraId={camB.Id}&violationType=NoVest&page=1&pageSize=100", TestMediaHelper.ApiJsonOptions);
            var trendsCamBVest = await client.GetFromJsonAsync<List<ViolationTrendBucketDto>>(
                $"/api/violations/summary/trends?siteId={site.Id}&cameraId={camB.Id}&violationType=NoVest&granularity=daily", TestMediaHelper.ApiJsonOptions);
            var byCamBVest = await client.GetFromJsonAsync<List<CameraViolationSummaryDto>>(
                $"/api/violations/summary/by-camera?siteId={site.Id}&cameraId={camB.Id}&violationType=NoVest", TestMediaHelper.ApiJsonOptions);

            Assert.Equal(2, pagedCamBVest!.TotalCount);
            Assert.Equal(2, trendsCamBVest!.Sum(b => b.TotalCount));
            Assert.Equal(2, byCamBVest!.Sum(c => c.TotalCount));
            Assert.Single(byCamBVest!);
            Assert.Equal(camB.Id, byCamBVest![0].CameraId);
        }
    }
}
