using Microsoft.Data.SqlClient;

namespace SafeZoneVision.IntegrationTests.Infrastructure;

public static class SqlServerTestConfig
{
    public const string ServerHost = "127.0.0.1,14333";
    public const string AllowedTestDatabasePrefix = "SafeZoneVisionDb_Phase2";

    public static string GetSaPassword()
    {
        string? fromEnv = Environment.GetEnvironmentVariable("MSSQL_SA_PASSWORD");
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return fromEnv.Trim();
        }

        string? envFilePath = FindRepoEnvFile();
        if (envFilePath is not null)
        {
            foreach (string rawLine in File.ReadAllLines(envFilePath))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
                {
                    continue;
                }

                int eqIndex = line.IndexOf('=');
                if (eqIndex <= 0)
                {
                    continue;
                }

                string key = line[..eqIndex].Trim();
                if (!string.Equals(key, "MSSQL_SA_PASSWORD", StringComparison.Ordinal))
                {
                    continue;
                }

                string value = line[(eqIndex + 1)..].Trim();
                if (value.Length >= 2 &&
                    ((value.StartsWith('"') && value.EndsWith('"')) ||
                     (value.StartsWith('\'') && value.EndsWith('\''))))
                {
                    value = value[1..^1];
                }

                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }

        throw new InvalidOperationException(
            "MSSQL_SA_PASSWORD was not found in environment variables or repository .env file.");
    }

    public static string BuildConnectionString(string databaseName)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = ServerHost,
            InitialCatalog = databaseName,
            UserID = "sa",
            Password = GetSaPassword(),
            TrustServerCertificate = true,
            Encrypt = false,
            ConnectTimeout = 15
        };

        return builder.ConnectionString;
    }

    public static async Task DropDatabaseIfExistsAsync(string databaseName, CancellationToken cancellationToken = default)
    {
        if (!databaseName.StartsWith(AllowedTestDatabasePrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Refusing to drop database '{databaseName}'. Only temporary test databases starting with '{AllowedTestDatabasePrefix}' may be dropped.");
        }

        SqlConnection.ClearAllPools();

        await using var connection = new SqlConnection(BuildConnectionString("master"));
        await connection.OpenAsync(cancellationToken);

        string escapedDbName = databaseName.Replace("]", "]]");
        string sql = $"""
            IF DB_ID(N'{databaseName.Replace("'", "''")}') IS NOT NULL
            BEGIN
                ALTER DATABASE [{escapedDbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE [{escapedDbName}];
            END
            """;

        await using var command = new SqlCommand(sql, connection);
        command.CommandTimeout = 30;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string? FindRepoEnvFile()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, ".env");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }
}
