using DevVault.Models;
using Microsoft.EntityFrameworkCore;

namespace DevVault.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<Project> Projects => Set<Project>();
    public DbSet<User> Users => Set<User>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<SavedRelease> SavedReleases => Set<SavedRelease>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        AuthSchema.Configure(modelBuilder);
        VaultSchema.Configure(modelBuilder);

        modelBuilder.Entity<SavedRelease>(entity =>
        {
            entity.HasKey(e => e.Id);

            entity.HasOne(d => d.User)
                  .WithMany(p => p.SavedReleases)
                  .HasForeignKey(d => d.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.CreatedAt);
        });
    }
}