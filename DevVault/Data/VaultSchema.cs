using DevVault.Models;
using Microsoft.EntityFrameworkCore;

namespace DevVault.Data;

internal static class VaultSchema
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        var project = modelBuilder.Entity<Project>();
        project.ToTable("Projects", table =>
        {
            table.HasCheckConstraint("CK_Projects_Name",
                """length(btrim("Name")) > 0 AND "Name" = btrim("Name") AND lower("Name") <> 'general'""");
            table.HasCheckConstraint("CK_Projects_Color",
                "\"Color\" IS NULL OR \"Color\" ~ '^#[a-fA-F0-9]{6}$'");
        });
        project.HasKey(p => p.Id);
        project.Property(p => p.Name).IsRequired().HasMaxLength(100);
        project.Property(p => p.TechStack).HasMaxLength(250);
        project.Property(p => p.Color).HasMaxLength(7);
        project.Property<string>("NameKey")
            .HasComputedColumnSql("lower(\"Name\")", stored: true);
        project.HasIndex("UserId", "NameKey").IsUnique();
        project.HasOne<User>().WithMany().HasForeignKey(p => p.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        var release = modelBuilder.Entity<SavedRelease>();
        release.HasKey(r => r.Id);
        release.HasOne(r => r.User).WithMany(u => u.SavedReleases)
            .HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        release.HasIndex(r => r.UserId);
        release.HasIndex(r => r.CreatedAt);
        release.HasOne<Project>().WithMany()
            .HasForeignKey(r => new { r.UserId, r.ProjectId })
            .HasPrincipalKey(p => new { p.UserId, p.Id })
            .OnDelete(DeleteBehavior.NoAction);
        release.HasIndex(r => new { r.UserId, r.ProjectId, r.CreatedAt });
        release.Property(r => r.Tags).IsRequired().HasColumnType("text[]")
            .HasDefaultValueSql("ARRAY[]::text[]");
        release.Property(r => r.ExecutiveSummary).IsRequired(false);
    }
}
