using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using SafeZoneVision.API.Hubs;
using SafeZoneVision.API.Middleware;
using SafeZoneVision.API.Options;
using SafeZoneVision.API.Security;
using SafeZoneVision.API.Services;
using SafeZoneVision.Application;
using SafeZoneVision.Application.Common.Interfaces;
using SafeZoneVision.Infrastructure;
using SafeZoneVision.Infrastructure.Options;
using SafeZoneVision.Infrastructure.Persistence;
using Serilog;

bool seedOnly = args.Any(a => string.Equals(a, "--seed-only", StringComparison.OrdinalIgnoreCase));

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, services, loggerConfiguration) =>
{
    loggerConfiguration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console(
            outputTemplate: "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} {Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}");
});

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        context.ProblemDetails.Instance = context.HttpContext.Request.Path;
        context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
    };
});
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.AddSignalR()
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.AddSingleton<IViolationNotifier, SignalRViolationNotifier>();

builder.Services.Configure<AiServiceOptions>(builder.Configuration.GetSection(AiServiceOptions.SectionName));
AiServiceOptions aiServiceOptions = builder.Configuration
    .GetSection(AiServiceOptions.SectionName)
    .Get<AiServiceOptions>() ?? new AiServiceOptions();
int aiTimeoutSeconds = Math.Clamp(aiServiceOptions.TimeoutSeconds, 1, 120);

builder.Services.AddHttpClient<IAiServiceGateway, AiServiceGateway>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(aiTimeoutSeconds);
});

builder.Services.AddHttpClient(AiServiceGateway.StreamHttpClientName, client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
});

string[] allowedCorsOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>()?
    .Where(origin => !string.IsNullOrWhiteSpace(origin))
    .Select(origin => origin.Trim().TrimEnd('/'))
    .Distinct(StringComparer.OrdinalIgnoreCase)
    .ToArray()
    ?? Array.Empty<string>();

if (allowedCorsOrigins.Length == 0)
{
    allowedCorsOrigins = new[] { "http://127.0.0.1:5173", "http://localhost:5173" };
}

builder.Services.AddCors(options =>
{
    options.AddPolicy("FrontendCors", policy =>
    {
        policy
            .WithOrigins(allowedCorsOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()
            .WithExposedHeaders("X-Ai-Sync-Status", "X-Ai-Sync-Message");
    });
});

JwtOptions jwtOptions = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();

if (!seedOnly)
{
    if (string.IsNullOrWhiteSpace(jwtOptions.SigningKey)
        || jwtOptions.SigningKey.Length < 32
        || Encoding.UTF8.GetByteCount(jwtOptions.SigningKey) < 32)
    {
        throw new InvalidOperationException(
            "JWT signing key 'Jwt:SigningKey' is missing or too short (minimum 32 characters/bytes required for HS256). " +
            "Configure environment variable 'Jwt__SigningKey' before starting the API.");
    }
}

byte[] signingKeyBytes = string.IsNullOrWhiteSpace(jwtOptions.SigningKey)
    ? new byte[32]
    : Encoding.UTF8.GetBytes(jwtOptions.SigningKey);

builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
    })
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtOptions.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(signingKeyBytes),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                if (string.IsNullOrEmpty(context.Token)
                    && string.IsNullOrWhiteSpace(context.Request.Headers.Authorization))
                {
                    PathString path = context.HttpContext.Request.Path;
                    bool isAllowedQueryTokenPath =
                        path.StartsWithSegments("/hubs")
                        || (path.StartsWithSegments("/api/cameras")
                            && path.Value is not null
                            && path.Value.EndsWith("/stream/mjpeg", StringComparison.OrdinalIgnoreCase));

                    if (isAllowedQueryTokenPath
                        && context.Request.Query.TryGetValue("access_token", out var accessToken)
                        && !string.IsNullOrWhiteSpace(accessToken))
                    {
                        context.Token = accessToken;
                    }
                }

                return Task.CompletedTask;
            }
        };
    })
    .AddScheme<AuthenticationSchemeOptions, ServiceApiKeyAuthenticationHandler>(
        ServiceApiKeyDefaults.AuthenticationScheme,
        _ => { });

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(PolicyNames.AdminOnly, policy =>
    {
        policy.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme);
        policy.RequireAuthenticatedUser();
        policy.RequireRole("Admin");
    })
    .AddPolicy(PolicyNames.SafetyOfficerOrAdmin, policy =>
    {
        policy.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme);
        policy.RequireAuthenticatedUser();
        policy.RequireRole("Admin", "SafetyOfficer");
    })
    .AddPolicy(PolicyNames.AllAuthenticatedRoles, policy =>
    {
        policy.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme);
        policy.RequireAuthenticatedUser();
        policy.RequireRole("Admin", "SafetyOfficer", "Viewer");
    })
    .AddPolicy(PolicyNames.AiServiceIngest, policy =>
    {
        policy.AddAuthenticationSchemes(ServiceApiKeyDefaults.AuthenticationScheme);
        policy.RequireAuthenticatedUser();
        policy.RequireClaim(ServiceApiKeyDefaults.ServiceKeyIdClaimType);
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "SafeZone Vision API",
        Version = "v1"
    });

    var jwtScheme = new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Description = "Enter JWT Bearer token: Bearer {token}",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Reference = new OpenApiReference
        {
            Type = ReferenceType.SecurityScheme,
            Id = JwtBearerDefaults.AuthenticationScheme
        }
    };

    var apiKeyScheme = new OpenApiSecurityScheme
    {
        Name = ServiceApiKeyDefaults.HeaderName,
        Description = "AI Service API Key passed via X-API-Key header",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.ApiKey,
        Reference = new OpenApiReference
        {
            Type = ReferenceType.SecurityScheme,
            Id = ServiceApiKeyDefaults.AuthenticationScheme
        }
    };

    options.AddSecurityDefinition(JwtBearerDefaults.AuthenticationScheme, jwtScheme);
    options.AddSecurityDefinition(ServiceApiKeyDefaults.AuthenticationScheme, apiKeyScheme);

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [jwtScheme] = Array.Empty<string>(),
        [apiKeyScheme] = Array.Empty<string>()
    });
});

var app = builder.Build();

if (seedOnly)
{
    using IServiceScope scope = app.Services.CreateScope();
    DatabaseSeeder seeder = scope.ServiceProvider.GetRequiredService<DatabaseSeeder>();
    SeedResult result = await seeder.SeedAsync();

    Console.WriteLine(
        $"Seed completed successfully. Roles={result.RolesCount}, Sites={result.SitesCount}, " +
        $"Cameras={result.CamerasCount}, DangerZones={result.DangerZonesCount}, Users={result.UsersCount}");
    return;
}

if (app.Configuration.GetValue<bool>("Database:AutoSeed"))
{
    try
    {
        using IServiceScope scope = app.Services.CreateScope();
        DatabaseSeeder seeder = scope.ServiceProvider.GetRequiredService<DatabaseSeeder>();
        await seeder.SeedAsync();
    }
    catch (Exception)
    {
        app.Logger.LogWarning(
            "Automatic database seeding skipped because the database is currently unreachable or not yet migrated.");
    }
}

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors("FrontendCors");
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHub<ViolationsHub>("/hubs/violations");

app.MapGet("/health", async (SafeZoneDbContext dbContext, CancellationToken requestAborted) =>
{
    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
    timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));

    try
    {
        dbContext.Database.SetCommandTimeout(3);
        await dbContext.Database.ExecuteSqlRawAsync("SELECT 1", timeoutCts.Token);

        return Results.Ok(new
        {
            status = "Healthy",
            database = "Connected",
            timestampUtc = DateTime.UtcNow
        });
    }
    catch (Exception)
    {
        return Results.Json(
            new
            {
                status = "Unhealthy",
                database = "Unreachable",
                timestampUtc = DateTime.UtcNow
            },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
})
.WithName("HealthCheck")
.WithOpenApi();

app.Run();

public partial class Program { }
