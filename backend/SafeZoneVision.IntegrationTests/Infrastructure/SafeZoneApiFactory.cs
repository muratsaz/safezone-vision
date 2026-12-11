using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SafeZoneVision.Application.Common.Interfaces;
using SafeZoneVision.Application.Contracts.Auth;
using SafeZoneVision.Domain.Entities;
using SafeZoneVision.Infrastructure.Persistence;
using Xunit;

namespace SafeZoneVision.IntegrationTests.Infrastructure;

public sealed class SafeZoneApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string TestDatabaseName = "SafeZoneVisionDb_Phase2Tests";

    public const string AdminEmail = "admin.phase2test@safezone.local";
    public const string AdminPassword = "AdminTest!Password2026";

    public const string SafetyOfficerEmail = "officer.phase2test@safezone.local";
    public const string SafetyOfficerPassword = "OfficerTest!Password2026";

    public const string ViewerEmail = "viewer.phase2test@safezone.local";
    public const string ViewerPassword = "ViewerTest!Password2026";

    public string ConnectionString { get; } = SqlServerTestConfig.BuildConnectionString(TestDatabaseName);

    public string EvidenceRootPath { get; } = Path.Combine(
        Path.GetTempPath(),
        $"safezone-phase2-evidence-{Guid.NewGuid():N}");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
        builder.UseSetting("Jwt:Issuer", "SafeZoneVision.Phase2Tests");
        builder.UseSetting("Jwt:Audience", "SafeZoneVision.Phase2TestClients");
        builder.UseSetting("Jwt:SigningKey", "SafeZoneVision-Phase2-IntegrationTest-SigningKey-64Bytes-Minimum!");
        builder.UseSetting("Jwt:AccessTokenMinutes", "15");
        builder.UseSetting("Jwt:RefreshTokenDays", "7");
        builder.UseSetting("EvidenceStorage:RootPath", EvidenceRootPath);
        builder.UseSetting("Database:AutoSeed", "false");

        builder.ConfigureAppConfiguration((_, configBuilder) =>
        {
            configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = ConnectionString,
                ["Jwt:Issuer"] = "SafeZoneVision.Phase2Tests",
                ["Jwt:Audience"] = "SafeZoneVision.Phase2TestClients",
                ["Jwt:SigningKey"] = "SafeZoneVision-Phase2-IntegrationTest-SigningKey-64Bytes-Minimum!",
                ["Jwt:AccessTokenMinutes"] = "15",
                ["Jwt:RefreshTokenDays"] = "7",
                ["EvidenceStorage:RootPath"] = EvidenceRootPath,
                ["Database:AutoSeed"] = "false"
            });
        });
    }

    public async Task InitializeAsync()
    {
        await SqlServerTestConfig.DropDatabaseIfExistsAsync(TestDatabaseName);
        Directory.CreateDirectory(EvidenceRootPath);

        // Ensure host & DI container are initialized
        using IServiceScope scope = Services.CreateScope();
        SafeZoneDbContext dbContext = scope.ServiceProvider.GetRequiredService<SafeZoneDbContext>();
        await dbContext.Database.MigrateAsync();

        DatabaseSeeder seeder = scope.ServiceProvider.GetRequiredService<DatabaseSeeder>();
        await seeder.SeedAsync();

        IPasswordHasher passwordHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        await EnsureUserAsync(dbContext, passwordHasher, AdminEmail, "Test Admin", AdminPassword, "Admin");
        await EnsureUserAsync(dbContext, passwordHasher, SafetyOfficerEmail, "Test Safety Officer", SafetyOfficerPassword, "SafetyOfficer");
        await EnsureUserAsync(dbContext, passwordHasher, ViewerEmail, "Test Viewer", ViewerPassword, "Viewer");
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        SqlConnection.ClearAllPools();
        await SqlServerTestConfig.DropDatabaseIfExistsAsync(TestDatabaseName);

        if (Directory.Exists(EvidenceRootPath))
        {
            try
            {
                Directory.Delete(EvidenceRootPath, recursive: true);
            }
            catch
            {
                // Best-effort cleanup of temp directory
            }
        }
    }

    public async Task<AuthResponse> LoginAsync(string email, string password)
    {
        using HttpClient client = CreateClient();
        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(email, password));

        response.EnsureSuccessStatusCode();
        AuthResponse? auth = await response.Content.ReadFromJsonAsync<AuthResponse>(TestMediaHelper.ApiJsonOptions);
        return auth ?? throw new InvalidOperationException("Login returned null AuthResponse.");
    }

    public async Task<(HttpClient Client, AuthResponse Auth)> CreateAuthenticatedClientAsync(string email, string password)
    {
        AuthResponse auth = await LoginAsync(email, password);
        HttpClient client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return (client, auth);
    }

    public HubConnection CreateSignalRConnection(string? accessToken, WebApplicationFactory<Program>? customFactory = null)
    {
        WebApplicationFactory<Program> targetFactory = customFactory ?? this;
        var hubUri = new Uri(targetFactory.Server.BaseAddress, "/hubs/violations");

        return new HubConnectionBuilder()
            .WithUrl(hubUri, options =>
            {
                options.HttpMessageHandlerFactory = _ => targetFactory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                if (!string.IsNullOrWhiteSpace(accessToken))
                {
                    options.AccessTokenProvider = () => Task.FromResult<string?>(accessToken);
                }
            })
            .AddJsonProtocol(options =>
            {
                options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
            })
            .Build();
    }

    public int CountEvidenceFiles()
    {
        if (!Directory.Exists(EvidenceRootPath))
        {
            return 0;
        }

        return Directory.GetFiles(EvidenceRootPath, "*", SearchOption.AllDirectories).Length;
    }

    private static async Task EnsureUserAsync(
        SafeZoneDbContext dbContext,
        IPasswordHasher passwordHasher,
        string email,
        string fullName,
        string password,
        string roleName)
    {
        string normalizedEmail = email.Trim().ToLowerInvariant();
        bool exists = await dbContext.Users.AnyAsync(u => u.Email == normalizedEmail);
        if (exists)
        {
            return;
        }

        Role role = await dbContext.Roles.SingleAsync(r => r.Name == roleName);
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = normalizedEmail,
            FullName = fullName,
            PasswordHash = passwordHasher.HashPassword(password),
            IsActive = true,
            IsDeleted = false,
            CreatedAtUtc = DateTime.UtcNow
        };

        dbContext.Users.Add(user);
        dbContext.UserRoles.Add(new UserRole
        {
            UserId = user.Id,
            RoleId = role.Id
        });

        await dbContext.SaveChangesAsync();
    }
}
