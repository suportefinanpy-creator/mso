using Microsoft.EntityFrameworkCore;
using Mso.Api.Domain;
using Mso.Api.Security;

namespace Mso.Api.Data;

public class MsoDbContext : DbContext
{
    private readonly TenantContext _tenant;
    public MsoDbContext(DbContextOptions<MsoDbContext> options, TenantContext tenant) : base(options) => _tenant = tenant;

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<AccountActionToken> AccountActionTokens => Set<AccountActionToken>();
    public DbSet<Client> Clients => Set<Client>();
    public DbSet<Appointment> Appointments => Set<Appointment>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<BillingWebhookEvent> BillingWebhookEvents => Set<BillingWebhookEvent>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Tenant>().Property(x => x.BillingRequestId).IsConcurrencyToken();
        b.Entity<User>().HasIndex(u => u.Email).IsUnique();
        b.Entity<RefreshToken>().HasIndex(r => r.TokenHash).IsUnique();
        b.Entity<AccountActionToken>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<AccountActionToken>().HasIndex(x => new { x.UserId, x.Purpose });
        b.Entity<AccountActionToken>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        b.Entity<Client>().HasIndex(c => c.TenantId);
        b.Entity<Appointment>().HasIndex(a => new { a.TenantId, a.StartsAt });
        b.Entity<BillingWebhookEvent>().HasIndex(x => x.EventId).IsUnique();
        b.Entity<BillingWebhookEvent>()
            .HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(x => x.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        // Isolamento entre empresas: toda consulta é filtrada pelo tenant do token.
        b.Entity<Client>().HasQueryFilter(c => c.TenantId == _tenant.TenantId);
        b.Entity<Appointment>().HasQueryFilter(a => a.TenantId == _tenant.TenantId);
    }
}
