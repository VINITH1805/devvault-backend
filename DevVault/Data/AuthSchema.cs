using DevVault.Models;
using Microsoft.EntityFrameworkCore;

namespace DevVault.Data;

internal static class AuthSchema
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        var user = modelBuilder.Entity<User>();
        user.HasKey(u => u.Id);
        user.Property(u => u.GitHubId).HasMaxLength(128).IsRequired(false);
        user.Property(u => u.GoogleId).HasMaxLength(128).IsRequired(false);
        user.Property(u => u.Email).HasMaxLength(320).IsRequired(false);
        user.Property<string?>("EmailKey")
            .HasComputedColumnSql("lower(\"Email\")", stored: true);

        user.HasIndex(u => u.GitHubId)
            .IsUnique()
            .HasFilter("\"GitHubId\" IS NOT NULL");

        user.HasIndex(u => u.GoogleId)
            .IsUnique()
            .HasFilter("\"GoogleId\" IS NOT NULL");

        user.HasIndex("EmailKey")
            .IsUnique()
            .HasFilter("\"EmailKey\" IS NOT NULL");

        var session = modelBuilder.Entity<UserSession>();
        session.ToTable("UserSessions");
        session.HasKey(s => s.Id);
        session.Property(s => s.TokenHash).IsRequired().HasMaxLength(64);
        session.Property(s => s.Provider).IsRequired().HasMaxLength(32);
        session.Property(s => s.UserAgent).HasMaxLength(256);
        session.Property(s => s.ReplacedByTokenHash).HasMaxLength(64);

        session.HasIndex(s => s.TokenHash).IsUnique();
        session.HasIndex(s => new { s.UserId, s.RevokedAt, s.ExpiresAt });

        session.HasOne(s => s.User)
            .WithMany(u => u.Sessions)
            .HasForeignKey(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}