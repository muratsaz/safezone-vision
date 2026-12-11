using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SafeZoneVision.Infrastructure.Persistence;
using SafeZoneVision.IntegrationTests.Infrastructure;
using Xunit;

namespace SafeZoneVision.IntegrationTests;

public sealed class MigrationTests
{
    private const string FreshDbName = "SafeZoneVisionDb_Phase2MigFresh";
    private const string UpgradeDbName = "SafeZoneVisionDb_Phase2MigUpgrade";

    private const string Phase1ThirdMigration = "20261211222304_TightenViolationEventModelScoreSubjectWhitespaceCheck";
    private const string Phase2FourthMigration = "20261211223110_AddPhase2ServiceKeysAndEvidenceMetadata";

    [Fact]
    public async Task FreshEmptyDatabase_MigrateToLatest_AppliesAll4Migrations_AndCreatesPhase2Tables()
    {
        await SqlServerTestConfig.DropDatabaseIfExistsAsync(FreshDbName);

        try
        {
            string connStr = SqlServerTestConfig.BuildConnectionString(FreshDbName);
            var options = new DbContextOptionsBuilder<SafeZoneDbContext>()
                .UseSqlServer(connStr)
                .Options;

            await using var dbContext = new SafeZoneDbContext(options);
            await dbContext.Database.MigrateAsync();

            List<string> appliedMigrations = (await dbContext.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Equal(4, appliedMigrations.Count);
            Assert.Contains(Phase1ThirdMigration, appliedMigrations);
            Assert.Contains(Phase2FourthMigration, appliedMigrations);

            Assert.True(await TableExistsAsync(connStr, "ServiceApiKeys"));
            Assert.True(await TableExistsAsync(connStr, "ServiceApiKeyCameras"));
        }
        finally
        {
            await SqlServerTestConfig.DropDatabaseIfExistsAsync(FreshDbName);
        }
    }

    [Fact]
    public async Task Phase1Database_UpgradeFrom3rdTo4thMigration_SucceedsCleanly_WithAll4MigrationsInHistory()
    {
        await SqlServerTestConfig.DropDatabaseIfExistsAsync(UpgradeDbName);

        try
        {
            string connStr = SqlServerTestConfig.BuildConnectionString(UpgradeDbName);
            var options = new DbContextOptionsBuilder<SafeZoneDbContext>()
                .UseSqlServer(connStr)
                .Options;

            await using var dbContext = new SafeZoneDbContext(options);
            IMigrator migrator = dbContext.GetService<IMigrator>();

            // Step 1: Migrate to Phase 1's 3rd migration
            await migrator.MigrateAsync(Phase1ThirdMigration);

            List<string> afterPhase1 = (await dbContext.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Equal(3, afterPhase1.Count);
            Assert.Contains(Phase1ThirdMigration, afterPhase1);
            Assert.DoesNotContain(Phase2FourthMigration, afterPhase1);
            Assert.False(await TableExistsAsync(connStr, "ServiceApiKeys"));

            // Step 2: Upgrade to Phase 2's 4th migration
            await migrator.MigrateAsync(Phase2FourthMigration);

            List<string> afterUpgrade = (await dbContext.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Equal(4, afterUpgrade.Count);
            Assert.Contains(Phase1ThirdMigration, afterUpgrade);
            Assert.Contains(Phase2FourthMigration, afterUpgrade);
            Assert.True(await TableExistsAsync(connStr, "ServiceApiKeys"));
            Assert.True(await TableExistsAsync(connStr, "ServiceApiKeyCameras"));
        }
        finally
        {
            await SqlServerTestConfig.DropDatabaseIfExistsAsync(UpgradeDbName);
        }
    }

    private static async Task<bool> TableExistsAsync(string connectionString, string tableName)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        await using var command = new SqlCommand(
            "SELECT CASE WHEN OBJECT_ID(@tableName, N'U') IS NOT NULL THEN 1 ELSE 0 END",
            connection);
        command.Parameters.AddWithValue("@tableName", $"dbo.{tableName}");

        object? result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result) == 1;
    }
}
