using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SafeZoneVision.Application.Common.Interfaces;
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
public sealed class EvidenceFailureAtomicityTests
{
    private readonly SafeZoneApiFactory _factory;

    public EvidenceFailureAtomicityTests(SafeZoneApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EvidenceStorageFailure_Returns500ProblemDetails_LeavesZeroDbRows_AndSendsZeroSignalRNotifications()
    {
        // Setup site, camera, and API key using main factory
        (HttpClient adminClient, _) = await _factory.CreateAuthenticatedClientAsync(
            SafeZoneApiFactory.AdminEmail, SafeZoneApiFactory.AdminPassword);
        using var _admin = adminClient;

        SiteDto site = (await (await adminClient.PostAsJsonAsync(
            "/api/sites", new CreateSiteRequest($"Atomicity Site {Guid.NewGuid():N}")))
            .Content.ReadFromJsonAsync<SiteDto>(TestMediaHelper.ApiJsonOptions))!;

        CameraDto camera = (await (await adminClient.PostAsJsonAsync(
            "/api/cameras", new CreateCameraRequest(site.Id, "Atomicity Cam", CameraSourceType.VideoFile, "samples/atom.mp4")))
            .Content.ReadFromJsonAsync<CameraDto>(TestMediaHelper.ApiJsonOptions))!;

        CreateServiceApiKeyResponse key = (await (await adminClient.PostAsJsonAsync(
            "/api/service-api-keys",
            new CreateServiceApiKeyRequest($"Atomicity Key {Guid.NewGuid():N}", CameraIds: [camera.Id])))
            .Content.ReadFromJsonAsync<CreateServiceApiKeyResponse>(TestMediaHelper.ApiJsonOptions))!;

        // Create derived factory with FailingEvidenceStorage injected
        using WebApplicationFactory<Program> failingFactory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IEvidenceStorage>();
                services.AddSingleton<IEvidenceStorage, FailingEvidenceStorage>();
            });
        });

        // Connect authenticated SignalR client to the derived factory
        AuthResponse officerAuth = await _factory.LoginAsync(
            SafeZoneApiFactory.SafetyOfficerEmail, SafeZoneApiFactory.SafetyOfficerPassword);

        var receivedNotifications = new ConcurrentBag<ViolationEventDto>();
        await using HubConnection hubConnection = _factory.CreateSignalRConnection(officerAuth.AccessToken, failingFactory);
        hubConnection.On<ViolationEventDto>("ViolationCreated", dto => receivedNotifications.Add(dto));
        await hubConnection.StartAsync();

        Guid failingEventId = Guid.NewGuid();
        using HttpClient aiClient = failingFactory.CreateClient();
        aiClient.DefaultRequestHeaders.Add("X-API-Key", key.ApiKey);

        using MultipartFormDataContent form = TestMediaHelper.BuildViolationIngestForm(
            eventId: failingEventId,
            cameraId: camera.Id,
            violationType: ViolationType.NoHelmet,
            occurredAtUtc: DateTime.UtcNow,
            imageBytes: TestMediaHelper.CreateValidPngBytes(),
            trackId: "trk-fail-atomicity",
            modelScore: 0.93,
            modelScoreSubject: "helmet_absent");

        HttpResponseMessage response = await aiClient.PostAsync("/api/ingest/violations", form);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);

        ProblemDetails? problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(TestMediaHelper.ApiJsonOptions);
        Assert.NotNull(problem);
        Assert.Equal(500, problem.Status);

        await Task.Delay(300);

        // Verify 0 DB rows for failingEventId (no half-record)
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            SafeZoneDbContext db = scope.ServiceProvider.GetRequiredService<SafeZoneDbContext>();
            int dbCount = await db.ViolationEvents.CountAsync(v => v.EventId == failingEventId);
            Assert.Equal(0, dbCount);
        }

        // Verify 0 SignalR notifications received for failingEventId
        Assert.DoesNotContain(receivedNotifications, n => n.EventId == failingEventId);
    }
}
