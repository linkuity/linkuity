using System.Reflection;

namespace Linkuity.Infrastructure.Postgres.Tests;

/// <summary>
/// Migrations are listed one by one as EmbeddedResource in the csproj, and DbUp runs only
/// what is embedded. So a new .sql file that nobody added to that list is not a migration
/// that fails — it is a migration that silently never runs, and the mismatch shows up much
/// later as a missing table on a fresh database while every test passes locally against an
/// already-migrated one.
///
/// Caught in practice: 0006 was written to disk and the csproj edit did not apply, leaving
/// six files and five entries. The counts were only compared because this class was about
/// to be written.
/// </summary>
public class MigrationsAreEmbeddedTests
{
    [Fact]
    public void EveryMigrationFileIsEmbeddedInTheAssembly()
    {
        var assembly = typeof(DbUpMigrator).Assembly;

        var embedded = assembly.GetManifestResourceNames()
            .Where(n => n.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .Select(n => n[(n.LastIndexOf('.', n.Length - 5) + 1)..])
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        var onDisk = Directory
            .GetFiles(MigrationsDirectory(), "*.sql")
            .Select(f => Path.GetFileName(f)!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(onDisk, embedded);
    }

    /// <summary>
    /// Walks up from the test binary to the repository, rather than assuming a relative
    /// depth that changes with the target framework or configuration.
    /// </summary>
    private static string MigrationsDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(
                dir.FullName, "src", "Linkuity.Infrastructure.Postgres", "Migrations");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException(
            "Could not locate src/Linkuity.Infrastructure.Postgres/Migrations from " +
            AppContext.BaseDirectory);
    }
}
