using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SafeZoneVision.Application.Contracts.Auth;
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
public sealed class ViolationIdempotencyAndSignalRTests
{
    private readonly SafeZoneApiFactory _factory;

    public ViolationIdempotencyAndSignalRTests(SafeZoneApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SequentialAndConcurrentDuplicateEventIds_AreIdempotent_WithSingleFile_SingleNotification_AndConflictReturns409()
    {
        (HttpClient adminClient, _) = await _factory.CreateAuthenticatedClientAsync(
            SafeZoneApiFactory.AdminEmail, SafeZoneApiFactory.AdminPassword);
        using var _admin = adminClient;

        SiteDto site = (await (await adminClient.PostAsJsonAsync(
            "/api/sites", new CreateSiteRequest($"Idemp Site {Guid.NewGuid():N}")))
            .Content.ReadFromJsonAsync<SiteDto>(TestMediaHelper.ApiJsonOptions))!;

        CameraDto camera = (await (await adminClient.PostAsJsonAsync(
            "/api/cameras", new CreateCameraRequest(site.Id, "Idemp Cam", CameraSourceType.VideoFile, "samples/idemp.mp4")))
            .Content.ReadFromJsonAsync<CameraDto>(TestMediaHelper.ApiJsonOptions))!;

        CreateServiceApiKeyResponse key = (await (await adminClient.PostAsJsonAsync(
            "/api/service-api-keys",
            new CreateServiceApiKeyRequest($"Idemp Key {Guid.NewGuid():N}", CameraIds: [camera.Id])))
            .Content.ReadFromJsonAsync<CreateServiceApiKeyResponse>(TestMediaHelper.ApiJsonOptions))!;

        // Connect authenticated SignalR HubConnection
        AuthResponse officerAuth = await _factory.LoginAsync(
            SafeZoneApiFactory.SafetyOfficerEmail, SafeZoneApiFactory.SafetyOfficerPassword);

        var receivedNotifications = new ConcurrentBag<ViolationEventDto>();
        await using HubConnection hubConnection = _factory.CreateSignalRConnection(officerAuth.AccessToken);
        hubConnection.On<ViolationEventDto>("ViolationCreated", dto => receivedNotifications.Add(dto));
        await hubConnection.StartAsync();

        byte[] pngBytes = TestMediaHelper.CreateValidPngBytes();

        // ============================================================
        // PART 1: Sequential duplicate EventId
        // ============================================================
        Guid seqEventId = Guid.NewGuid();
        DateTime seqOccurredAt = new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);
        int filesBeforeSeq = _factory.CountEvidenceFiles();

        using (HttpClient aiClient = _factory.CreateClient())
        {
            aiClient.DefaultRequestHeaders.Add("X-API-Key", key.ApiKey);

            using MultipartFormDataContent form1 = TestMediaHelper.BuildViolationIngestForm(
                eventId: seqEventId,
                cameraId: camera.Id,
                violationType: ViolationType.NoHelmet,
                occurredAtUtc: seqOccurredAt,
                imageBytes: pngBytes,
                trackId: "trk-seq-1",
                modelScore: 0.94,
                modelScoreSubject: "helmet_absent");

            HttpResponseMessage resp1 = await aiClient.PostAsync("/api/ingest/violations", form1);
            Assert.Equal(HttpStatusCode.Created, resp1.StatusCode);

            using MultipartFormDataContent form2 = TestMediaHelper.BuildViolationIngestForm(
                eventId: seqEventId,
                cameraId: camera.Id,
                violationType: ViolationType.NoHelmet,
                occurredAtUtc: seqOccurredAt,
                imageBytes: pngBytes,
                trackId: "trk-seq-1",
                modelScore: 0.94,
                modelScoreSubject: "helmet_absent");

            HttpResponseMessage resp2 = await aiClient.PostAsync("/api/ingest/violations", form2);
            Assert.Equal(HttpStatusCode.OK, resp2.StatusCode);
        }

        await WaitForConditionAsync(() => receivedNotifications.Count(n => n.EventId == seqEventId) >= 1, TimeSpan.FromSeconds(5));
        await Task.Delay(300); // Ensure no extra duplicate notification arrives

        Assert.Equal(1, receivedNotifications.Count(n => n.EventId == seqEventId));
        Assert.Equal(filesBeforeSeq + 1, _factory.CountEvidenceFiles());

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            SafeZoneDbContext db = scope.ServiceProvider.GetRequiredService<SafeZoneDbContext>();
            Assert.Equal(1, await db.ViolationEvents.CountAsync(v => v.EventId == seqEventId));
        }

        // ============================================================
        // PART 2: Concurrent duplicate EventId (5 parallel requests)
        // ============================================================
        Guid concEventId = Guid.NewGuid();
        DateTime concOccurredAt = new DateTime(2026, 12, 11, 10, 5, 0, DateTimeKind.Utc);
        int filesBeforeConc = _factory.CountEvidenceFiles();

        Task<HttpStatusCode>[] parallelTasks = Enumerable.Range(0, 5)
            .Select(async _ =>
            {
                using HttpClient aiClient = _factory.CreateClient();
                aiClient.DefaultRequestHeaders.Add("X-API-Key", key.ApiKey);

                using MultipartFormDataContent form = TestMediaHelper.BuildViolationIngestForm(
                    eventId: concEventId,
                    cameraId: camera.Id,
                    violationType: ViolationType.NoVest,
                    occurredAtUtc: concOccurredAt,
                    imageBytes: pngBytes,
                    trackId: "trk-conc-1",
                    modelScore: 0.89,
                    modelScoreSubject: "vest_absent");

                HttpResponseMessage response = await aiClient.PostAsync("/api/ingest/violations", form);
                return response.StatusCode;
            })
            .ToArray();

        HttpStatusCode[] statusCodes = await Task.WhenAll(parallelTasks);

        Assert.Equal(1, statusCodes.Count(s => s == HttpStatusCode.Created));
        Assert.Equal(4, statusCodes.Count(s => s == HttpStatusCode.OK));

        await WaitForConditionAsync(() => receivedNotifications.Count(n => n.EventId == concEventId) >= 1, TimeSpan.FromSeconds(5));
        await Task.Delay(300);

        Assert.Equal(1, receivedNotifications.Count(n => n.EventId == concEventId));
        Assert.Equal(filesBeforeConc + 1, _factory.CountEvidenceFiles());

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            SafeZoneDbContext db = scope.ServiceProvider.GetRequiredService<SafeZoneDbContext>();
            Assert.Equal(1, await db.ViolationEvents.CountAsync(v => v.EventId == concEventId));
        }

        // ============================================================
        // PART 3: Conflicting payload with SAME EventId -> 409 Conflict
        // ============================================================
        using (HttpClient aiClient = _factory.CreateClient())
        {
            aiClient.DefaultRequestHeaders.Add("X-API-Key", key.ApiKey);

            using MultipartFormDataContent conflictForm = TestMediaHelper.BuildViolationIngestForm(
                eventId: seqEventId,
                cameraId: camera.Id,
                violationType: ViolationType.NoVest, // Different ViolationType!
                occurredAtUtc: seqOccurredAt,
                imageBytes: pngBytes,
                trackId: "trk-conflict-999",
                modelScore: 0.94,
                modelScoreSubject: "vest_absent");

            HttpResponseMessage conflictResp = await aiClient.PostAsync("/api/ingest/violations", conflictForm);
            Assert.Equal(HttpStatusCode.Conflict, conflictResp.StatusCode);

            ProblemDetails? conflictProblem = await conflictResp.Content.ReadFromJsonAsync<ProblemDetails>(TestMediaHelper.ApiJsonOptions);
            Assert.NotNull(conflictProblem);
            Assert.Equal(409, conflictProblem.Status);
        }

        await Task.Delay(300);

        // Original DB row unchanged and no extra SignalR notification
        Assert.Equal(1, receivedNotifications.Count(n => n.EventId == seqEventId));
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            SafeZoneDbContext db = scope.ServiceProvider.GetRequiredService<SafeZoneDbContext>();
            var original = await db.ViolationEvents.AsNoTracking().SingleAsync(v => v.EventId == seqEventId);
            Assert.Equal(ViolationType.NoHelmet, original.ViolationType);
            Assert.Equal("trk-seq-1", original.TrackId);
        }
    }

    private static async Task WaitForConditionAsync(Func<bool> predicate, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!predicate() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }
    }
}
