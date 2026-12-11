using Microsoft.EntityFrameworkCore;

namespace OpenHost.Panel.Data;

public class PanelDbContext(DbContextOptions<PanelDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Server> Servers => Set<Server>();
    public DbSet<HostingPlan> Plans => Set<HostingPlan>();
    public DbSet<PlanQuota> PlanQuotas => Set<PlanQuota>();
    public DbSet<PlanService> PlanServices => Set<PlanService>();
    public DbSet<PackageService> PackageServices => Set<PackageService>();
    public DbSet<Package> Packages => Set<Package>();
    public DbSet<ServiceItem> ServiceItems => Set<ServiceItem>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.HasIndex(x => x.Username).IsUnique();
            e.Property(x => x.Username).HasMaxLength(64);
            e.Property(x => x.Email).HasMaxLength(256);
            e.HasOne(x => x.Parent).WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Server>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(128);
            e.HasIndex(x => x.CertificateThumbprint).IsUnique();
        });

        b.Entity<HostingPlan>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(128);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Quotas).WithOne().HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PlanService>(e =>
        {
            e.HasKey(x => new { x.PlanId, x.Kind });
            e.Property(x => x.Kind).HasMaxLength(32);
            e.HasOne<HostingPlan>().WithMany(p => p.Services).HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Server).WithMany().HasForeignKey(x => x.ServerId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<PackageService>(e =>
        {
            e.HasKey(x => new { x.PackageId, x.Kind });
            e.Property(x => x.Kind).HasMaxLength(32);
            e.HasOne<Package>().WithMany(p => p.Services).HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Server).WithMany().HasForeignKey(x => x.ServerId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<PlanQuota>(e =>
        {
            e.HasKey(x => new { x.PlanId, x.QuotaKey });
            e.Property(x => x.QuotaKey).HasMaxLength(64);
        });

        b.Entity<Package>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(128);
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Plan).WithMany().HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ServiceItem>(e =>
        {
            e.Property(x => x.ItemType).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(256);
            e.HasIndex(x => new { x.ItemType, x.Name }).IsUnique();
            e.HasIndex(x => x.ParentItemId);
            e.HasOne(x => x.Package).WithMany(p => p.Items).HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Job>(e =>
        {
            e.Property(x => x.Type).HasMaxLength(64);
            e.HasIndex(x => new { x.ServerId, x.Status });
        });

        b.Entity<AuditEntry>(e => e.Property(x => x.Action).HasMaxLength(64));

        // SQLite (dev/tests) cannot order or compare DateTimeOffset; store as ticks there.
        if (Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
        {
            foreach (var entity in b.Model.GetEntityTypes())
            foreach (var prop in entity.GetProperties())
            {
                if (prop.ClrType == typeof(DateTimeOffset))
                    prop.SetValueConverter(new Microsoft.EntityFrameworkCore.Storage.ValueConversion.DateTimeOffsetToBinaryConverter());
                else if (prop.ClrType == typeof(DateTimeOffset?))
                    prop.SetValueConverter(new Microsoft.EntityFrameworkCore.Storage.ValueConversion.DateTimeOffsetToBinaryConverter());
            }
        }
    }
}
