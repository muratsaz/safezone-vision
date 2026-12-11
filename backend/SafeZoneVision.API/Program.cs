using Microsoft.EntityFrameworkCore;
using SafeZoneVision.Application;
using SafeZoneVision.Infrastructure;
using SafeZoneVision.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

bool seedOnly = args.Any(a => string.Equals(a, "--seed-only", StringComparison.OrdinalIgnoreCase));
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

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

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
