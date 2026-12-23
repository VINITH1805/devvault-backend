using DevVault.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static class MigrationChecks
{
    public static async Task VerifyUpgradeAsync(NpgsqlConnectionStringBuilder connection, AppDbContext admin)
    {
        // Use a private search path. Never downgrade the main integration schema.
        const string schema = "devvault_migration_check";
        var isolated = new NpgsqlConnectionStringBuilder(connection.ConnectionString)
        {
            SearchPath = schema,
            Pooling = false
        };
        await admin.Database.ExecuteSqlRawAsync("CREATE SCHEMA devvault_migration_check");
        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(isolated.ConnectionString).Options;
            await using var db = new AppDbContext(options);
            await db.Database.MigrateAsync("20260526120846_InitialCreate");
            var user = Guid.NewGuid();
            var release = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Users" ("Id", "Username", "Name", "AvatarUrl", "GitHubId", "CreatedAt")
                VALUES ({user}, 'legacy', 'Legacy', '', 'legacy-id', NOW())
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "SavedReleases" ("Id", "UserId", "Title", "RawInput", "MarkdownNotes",
                    "SocialPost", "SemanticVersion", "CreatedAt")
                VALUES ({release}, {user}, 'Existing', 'Input', 'Notes', 'Post', 'Patch', NOW())
                """);
            await db.Database.MigrateAsync("20261215192005_AddVaultProjects");
            await db.Database.MigrateAsync();
            await db.Database.MigrateAsync();
            var row = await db.SavedReleases.AsNoTracking().SingleAsync();
            if (row.Id != release || row.UserId != user || row.ProjectId != null ||
                row.MarkdownNotes != "Notes" || row.Tags.Length != 0 ||
                !await db.Users.AnyAsync(u => u.Id == user && u.GitHubId == "legacy-id"))
                throw new InvalidOperationException("Existing data changed during upgrade.");
            Console.WriteLine("PASS populated migration upgrade and repeated update");
        }
        finally
        {
            await admin.Database.ExecuteSqlRawAsync("DROP SCHEMA devvault_migration_check CASCADE");
        }
    }
}
