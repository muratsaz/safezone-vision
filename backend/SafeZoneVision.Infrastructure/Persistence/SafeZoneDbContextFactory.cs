using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SafeZoneVision.Infrastructure.Persistence;

/// <summary>
/// Design-time factory used by EF Core CLI tools (<c>dotnet ef</c>).
/// Reads <c>ConnectionStrings__DefaultConnection</c> from the process environment,
/// falling back to the repository root <c>.env</c> file if not already exported in the shell.
/// </summary>
public sealed class SafeZoneDbContextFactory : IDesignTimeDbContextFactory<SafeZoneDbContext>
{
    private const string ConnectionStringEnvVar = "ConnectionStrings__DefaultConnection";

    public SafeZoneDbContext CreateDbContext(string[] args)
    {
        string? connectionString = Environment.GetEnvironmentVariable(ConnectionStringEnvVar);

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = TryReadFromDotEnv(ConnectionStringEnvVar);
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Design-time connection string is missing. Set environment variable '{ConnectionStringEnvVar}' " +
                "or define it in the repository root '.env' file.");
        }

        var optionsBuilder = new DbContextOptionsBuilder<SafeZoneDbContext>();
        optionsBuilder.UseSqlServer(
            connectionString,
            sqlOptions => sqlOptions.MigrationsAssembly(typeof(SafeZoneDbContext).Assembly.FullName));

        return new SafeZoneDbContext(optionsBuilder.Options);
    }

    private static string? TryReadFromDotEnv(string key)
    {
        DirectoryInfo? dir = new DirectoryInfo(Directory.GetCurrentDirectory());

        for (int depth = 0; depth < 5 && dir is not null; depth++)
        {
            string envFilePath = Path.Combine(dir.FullName, ".env");
            if (File.Exists(envFilePath))
            {
                foreach (string rawLine in File.ReadAllLines(envFilePath))
                {
                    string line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
                    {
                        continue;
                    }

                    int separatorIndex = line.IndexOf('=');
                    if (separatorIndex <= 0)
                    {
                        continue;
                    }

                    string currentKey = line[..separatorIndex].Trim();
                    if (!string.Equals(currentKey, key, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string value = line[(separatorIndex + 1)..].Trim();
                    if ((value.StartsWith('"') && value.EndsWith('"') && value.Length >= 2) ||
                        (value.StartsWith('\'') && value.EndsWith('\'') && value.Length >= 2))
                    {
                        value = value[1..^1];
                    }

                    return value;
                }
            }

            dir = dir.Parent;
        }

        return null;
    }
}
