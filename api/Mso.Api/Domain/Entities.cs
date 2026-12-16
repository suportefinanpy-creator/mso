namespace Mso.Api.Domain;

public enum Plan { Free = 0, Plus = 1, Professional = 2 }
public enum BillingCycle { Monthly = 0, Annual = 1 }
public enum AppointmentStatus { Pending = 0, Confirmed = 1, Cancelled = 2 }
public enum AccountActionPurpose { VerifyEmail = 0, ResetPassword = 1 }
public enum BillingStatus { Inactive = 0, Pending = 1, Active = 2, Cancelled = 3, PastDue = 4 }

public class Tenant
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public Plan Plan { get; set; } = Plan.Free;
    public BillingCycle BillingCycle { get; set; } = BillingCycle.Monthly;
    public BillingStatus BillingStatus { get; set; } = BillingStatus.Inactive;
    public string? BillingProviderReference { get; set; }
    public Plan? BillingPendingPlan { get; set; }
    public string? BillingCheckoutUrl { get; set; }
    public string? BillingRequestId { get; set; }
    public DateTime? BillingCurrentPeriodEnd { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class BillingWebhookEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string EventId { get; set; } = "";
    public string Type { get; set; } = "";
    public string ResourceId { get; set; } = "";
    public Guid? TenantId { get; set; }
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
}

public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";          // sempre minúsculo
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = "Admin";      // Admin = papel do dono, não um login
    public bool EmailConfirmed { get; set; }
    public bool TwoFactorEnabled { get; set; }
    public string? TwoFactorSecret { get; set; }
    public int FailedLogins { get; set; }
    public DateTime? LockoutEnd { get; set; }
    public DateTime ConsentAt { get; set; }          // consentimento LGPD
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}

public class AccountActionToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = "";
    public AccountActionPurpose Purpose { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UsedAt { get; set; }
}

public class Client
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Appointment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public Guid? ClientId { get; set; }
    public string Title { get; set; } = "";
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    public AppointmentStatus Status { get; set; } = AppointmentStatus.Pending;
    public string? Notes { get; set; }
}

public class AuditLog
{
    public long Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? UserId { get; set; }
    public string Action { get; set; } = "";
    public DateTime At { get; set; } = DateTime.UtcNow;
}
