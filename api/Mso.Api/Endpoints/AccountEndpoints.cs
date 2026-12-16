using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using OtpNet;
using Mso.Api.Data;
using Mso.Api.Domain;
using Mso.Api.Security;

namespace Mso.Api.Endpoints;

/// <summary>Dados públicos do perfil da conta autenticada.</summary>
public sealed record ProfileResponse(
    string Name,
    string Email,
    string BusinessName,
    string Plan,
    string BillingCycle,
    string BillingStatus,
    string? BillingPendingPlan,
    bool BillingCanRetry,
    DateTimeOffset? BillingCurrentPeriodEnd,
    string? BillingCheckoutUrl,
    bool EmailConfirmed,
    bool TwoFactorEnabled);

/// <summary>Dados para atualizar o nome do perfil da conta autenticada.</summary>
public sealed record UpdateProfileRequest : IValidatedRequest
{
    [Required]
    [StringLength(120, MinimumLength = 2)]
    public string Name { get; init; } = string.Empty;
}

/// <summary>Credenciais para trocar a senha da conta autenticada.</summary>
public sealed record ChangePasswordRequest : IValidatedRequest
{
    [Required, StringLength(200)]
    public string CurrentPassword { get; init; } = string.Empty;

    [Required, StringLength(200, MinimumLength = 10)]
    public string NewPassword { get; init; } = string.Empty;
}

/// <summary>Senha necessária para excluir a conta autenticada.</summary>
public sealed record DeleteAccountRequest : IValidatedRequest
{
    [Required, StringLength(200)]
    public string Password { get; init; } = string.Empty;
}

/// <summary>Dados necessários para confirmar ou desativar MFA TOTP.</summary>
public sealed record TotpCodeRequest : IValidatedRequest
{
    [Required, StringLength(6, MinimumLength = 6)]
    public string Code { get; init; } = string.Empty;
}

/// <summary>Dados necessários para desativar MFA TOTP.</summary>
public sealed record DisableTotpRequest : IValidatedRequest
{
    [Required, StringLength(200)]
    public string Password { get; init; } = string.Empty;

    [Required, StringLength(6, MinimumLength = 6)]
    public string Code { get; init; } = string.Empty;
}

/// <summary>Representa a cópia exportada dos dados da conta e do negócio.</summary>
public sealed record AccountDataExportResponse(
    int SchemaVersion,
    DateTimeOffset ExportedAt,
    ExportedAccountResponse Account,
    ExportedBusinessResponse Business,
    IReadOnlyList<ExportedClientResponse> Clients,
    IReadOnlyList<ExportedAppointmentResponse> Appointments,
    IReadOnlyList<ExportedAuditLogResponse> AuditLogs);

/// <summary>Representa os dados pessoais do titular da conta exportados.</summary>
public sealed record ExportedAccountResponse(
    string Name,
    string Email,
    bool EmailConfirmed,
    DateTimeOffset ConsentAt,
    DateTimeOffset CreatedAt);

/// <summary>Representa os dados básicos do negócio exportados.</summary>
public sealed record ExportedBusinessResponse(
    string Name,
    Plan Plan,
    BillingCycle BillingCycle,
    DateTimeOffset CreatedAt);

/// <summary>Representa um cliente incluído na exportação do negócio.</summary>
public sealed record ExportedClientResponse(
    Guid Id,
    Guid TenantId,
    string Name,
    string? Phone,
    string? Email,
    string? Notes,
    DateTimeOffset CreatedAt);

/// <summary>Representa um compromisso incluído na exportação do negócio.</summary>
public sealed record ExportedAppointmentResponse(
    Guid Id,
    Guid TenantId,
    Guid? ClientId,
    string Title,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    AppointmentStatus Status,
    string? Notes);

/// <summary>Representa uma ação de auditoria do titular da conta.</summary>
public sealed record ExportedAuditLogResponse(
    long Id,
    string Action,
    DateTimeOffset At);

public static class AccountEndpoints
{
    public static void MapAccount(this WebApplication app)
    {
        var g = app.MapGroup("/api/account")
            .RequireAuthorization()
            .AddEndpointFilterFactory(RequestValidationFilter.Create);

        g.MapGet("/profile", async (MsoDbContext db, TenantContext t, CancellationToken cancellationToken) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(
                u => u.Id == t.UserId && u.TenantId == t.TenantId, cancellationToken);
            var tenant = await db.Tenants.FirstOrDefaultAsync(x => x.Id == t.TenantId, cancellationToken);
            if (user == null || tenant == null) return Results.NotFound();

            return Results.Ok(new ProfileResponse(
                user.Name,
                user.Email,
                tenant.Name,
                tenant.Plan.ToString(),
                tenant.BillingCycle.ToString(),
                tenant.BillingStatus.ToString(),
                tenant.BillingPendingPlan?.ToString(),
                tenant.BillingStatus == BillingStatus.Pending &&
                    tenant.BillingRequestId is not null &&
                    tenant.BillingCheckoutUrl is null,
                tenant.BillingCurrentPeriodEnd is { } periodEnd
                    ? new DateTimeOffset(DateTime.SpecifyKind(periodEnd, DateTimeKind.Utc))
                    : null,
                tenant.BillingStatus == BillingStatus.Pending ? tenant.BillingCheckoutUrl : null,
                user.EmailConfirmed,
                user.TwoFactorEnabled));
        })
        .WithName("GetAccountProfile")
        .WithSummary("Consulta o perfil da conta autenticada.")
        .Produces<ProfileResponse>()
        .Produces(StatusCodes.Status404NotFound);

        g.MapPatch("/profile", async (
            UpdateProfileRequest request, MsoDbContext db, TenantContext t, CancellationToken cancellationToken) =>
        {
            var name = request.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.Length < 2 || name.Length > 120)
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    [nameof(request.Name)] = ["O nome deve ter entre 2 e 120 caracteres."]
                });

            var user = await db.Users.FirstOrDefaultAsync(
                u => u.Id == t.UserId && u.TenantId == t.TenantId, cancellationToken);
            if (user == null) return Results.NotFound();

            user.Name = name;
            db.AuditLogs.Add(new AuditLog { TenantId = t.TenantId, UserId = t.UserId, Action = "update_profile" });
            await db.SaveChangesAsync(cancellationToken);

            return Results.NoContent();
        })
        .WithName("UpdateAccountProfile")
        .WithSummary("Atualiza o nome do perfil da conta autenticada.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status404NotFound);

        // LGPD: portabilidade / backup dos dados da empresa
        g.MapGet("/export", async (
            MsoDbContext db,
            TenantContext t,
            CancellationToken cancellationToken) =>
        {
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(
                x => x.Id == t.UserId && x.TenantId == t.TenantId,
                cancellationToken);
            var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(
                x => x.Id == t.TenantId,
                cancellationToken);
            if (user is null || tenant is null)
                return Results.NotFound();

            var clients = await db.Clients.AsNoTracking()
                .Where(x => x.TenantId == t.TenantId)
                .OrderBy(x => x.Name)
                .ToListAsync(cancellationToken);
            var appointments = await db.Appointments.AsNoTracking()
                .Where(x => x.TenantId == t.TenantId)
                .OrderBy(x => x.StartsAt)
                .ToListAsync(cancellationToken);
            var auditLogs = await db.AuditLogs.AsNoTracking()
                .Where(x => x.TenantId == t.TenantId && x.UserId == t.UserId)
                .OrderBy(x => x.At)
                .ToListAsync(cancellationToken);

            return Results.Ok(new AccountDataExportResponse(
                SchemaVersion: 1,
                ExportedAt: DateTimeOffset.UtcNow,
                Account: new ExportedAccountResponse(
                    user.Name,
                    user.Email,
                    user.EmailConfirmed,
                    AsUtcOffset(user.ConsentAt),
                    AsUtcOffset(user.CreatedAt)),
                Business: new ExportedBusinessResponse(
                    tenant.Name,
                    tenant.Plan,
                    tenant.BillingCycle,
                    AsUtcOffset(tenant.CreatedAt)),
                Clients: clients.Select(client => new ExportedClientResponse(
                    client.Id,
                    client.TenantId,
                    client.Name,
                    client.Phone,
                    client.Email,
                    client.Notes,
                    AsUtcOffset(client.CreatedAt))).ToArray(),
                Appointments: appointments.Select(appointment => new ExportedAppointmentResponse(
                    appointment.Id,
                    appointment.TenantId,
                    appointment.ClientId,
                    appointment.Title,
                    AsUtcOffset(appointment.StartsAt),
                    AsUtcOffset(appointment.EndsAt),
                    appointment.Status,
                    appointment.Notes)).ToArray(),
                AuditLogs: auditLogs.Select(log => new ExportedAuditLogResponse(
                    log.Id,
                    log.Action,
                    AsUtcOffset(log.At))).ToArray()));
        })
        .WithName("ExportAccountData")
        .WithSummary("Exporta os dados do titular e do negócio autenticado.")
        .Produces<AccountDataExportResponse>()
        .Produces(StatusCodes.Status404NotFound);

        g.MapPost("/mfa/enroll", async (
            MsoDbContext db,
            TenantContext t,
            CancellationToken cancellationToken) =>
        {
            var user = await db.Users.FirstAsync(
                x => x.Id == t.UserId && x.TenantId == t.TenantId,
                cancellationToken);
            var tenant = await db.Tenants.FirstAsync(
                x => x.Id == t.TenantId,
                cancellationToken);
            var secretBytes = KeyGeneration.GenerateRandomKey(20);
            var secretBase32 = Base32Encoding.ToString(secretBytes);
            user.TwoFactorSecret = secretBase32;
            await db.SaveChangesAsync(cancellationToken);

            var issuer = Uri.EscapeDataString("MSO");
            var label = Uri.EscapeDataString($"{tenant.Name}:{user.Email}");
            var otpauthUri =
                $"otpauth://totp/{issuer}:{label}?secret={secretBase32}&issuer={issuer}&digits=6&period=30";

            return Results.Ok(new
            {
                secret = secretBase32,
                otpauthUri
            });
        })
        .WithName("EnrollAccountTotp")
        .WithSummary("Gera um segredo TOTP pendente de confirmação.");

        g.MapPost("/mfa/confirm", async (
            TotpCodeRequest request,
            MsoDbContext db,
            TenantContext t,
            CancellationToken cancellationToken) =>
        {
            var user = await db.Users.FirstAsync(
                x => x.Id == t.UserId && x.TenantId == t.TenantId,
                cancellationToken);
            if (string.IsNullOrWhiteSpace(user.TwoFactorSecret) ||
                !VerifyTotp(user.TwoFactorSecret, request.Code))
                return Results.BadRequest(new { error = "Código TOTP inválido." });

            user.TwoFactorEnabled = true;
            db.AuditLogs.Add(new AuditLog
            {
                TenantId = t.TenantId,
                UserId = t.UserId,
                Action = "enable_mfa"
            });
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        })
        .WithName("ConfirmAccountTotp")
        .WithSummary("Confirma o primeiro código TOTP e ativa o MFA.");

        g.MapPost("/mfa/disable", async (
            DisableTotpRequest request,
            MsoDbContext db,
            TenantContext t,
            CancellationToken cancellationToken) =>
        {
            var user = await db.Users.FirstAsync(
                x => x.Id == t.UserId && x.TenantId == t.TenantId,
                cancellationToken);
            if (!PasswordHasher.Verify(request.Password, user.PasswordHash))
                return Results.Json(new { error = "Senha atual incorreta." }, statusCode: 401);
            if (string.IsNullOrWhiteSpace(user.TwoFactorSecret) ||
                !VerifyTotp(user.TwoFactorSecret, request.Code))
                return Results.BadRequest(new { error = "Código TOTP inválido." });

            user.TwoFactorEnabled = false;
            user.TwoFactorSecret = null;
            db.AuditLogs.Add(new AuditLog
            {
                TenantId = t.TenantId,
                UserId = t.UserId,
                Action = "disable_mfa"
            });
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        })
        .WithName("DisableAccountTotp")
        .WithSummary("Desativa o MFA após validar senha e código TOTP.");

        g.MapPost("/change-password", async (
            ChangePasswordRequest r,
            MsoDbContext db,
            TenantContext t,
            CancellationToken cancellationToken) =>
        {
            var user = await db.Users.FirstAsync(u => u.Id == t.UserId, cancellationToken);
            if (!PasswordHasher.Verify(r.CurrentPassword, user.PasswordHash))
                return Results.Json(new { error = "Senha atual incorreta." }, statusCode: 401);
            var tenant = await db.Tenants.FirstAsync(x => x.Id == t.TenantId, cancellationToken);
            var err = PasswordHasher.Validate(r.NewPassword, tenant.Name);
            if (err != null) return Results.BadRequest(new { error = err });
            user.PasswordHash = PasswordHasher.Hash(r.NewPassword);
            // revoga todas as sessões
            await db.RefreshTokens.Where(x => x.UserId == user.Id && x.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTime.UtcNow), cancellationToken);
            await db.AccountActionTokens
                .Where(x => x.UserId == user.Id && x.Purpose == AccountActionPurpose.ResetPassword)
                .ExecuteDeleteAsync(cancellationToken);
            db.AuditLogs.Add(new AuditLog { TenantId = t.TenantId, UserId = user.Id, Action = "change_password" });
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        // LGPD: apagar dados (mantém a conta)
        g.MapDelete("/data", async (
            MsoDbContext db,
            TenantContext t,
            CancellationToken cancellationToken) =>
        {
            await db.Appointments.ExecuteDeleteAsync(cancellationToken);
            await db.Clients.ExecuteDeleteAsync(cancellationToken);
            await db.AccountActionTokens
                .Where(x => x.UserId == t.UserId)
                .ExecuteDeleteAsync(cancellationToken);
            db.AuditLogs.Add(new AuditLog { TenantId = t.TenantId, UserId = t.UserId, Action = "erase_data" });
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        // LGPD: excluir conta e todos os dados (exige senha)
        g.MapPost("/delete", async (
            DeleteAccountRequest r,
            MsoDbContext db,
            TenantContext t,
            CancellationToken cancellationToken) =>
        {
            var user = await db.Users.FirstAsync(u => u.Id == t.UserId, cancellationToken);
            if (!PasswordHasher.Verify(r.Password, user.PasswordHash))
                return Results.Json(new { error = "Senha incorreta." }, statusCode: 401);
            var tid = t.TenantId;
            await db.Appointments.ExecuteDeleteAsync(cancellationToken);
            await db.Clients.ExecuteDeleteAsync(cancellationToken);
            var userIds = db.Users.Where(u => u.TenantId == tid).Select(u => u.Id);
            await db.RefreshTokens.Where(x => userIds.Contains(x.UserId)).ExecuteDeleteAsync(cancellationToken);
            await db.AuditLogs.Where(x => x.TenantId == tid).ExecuteDeleteAsync(cancellationToken);
            await db.Users.Where(u => u.TenantId == tid).ExecuteDeleteAsync(cancellationToken);
            await db.Tenants.Where(x => x.Id == tid).ExecuteDeleteAsync(cancellationToken);
            return Results.NoContent();
        });
    }

    private static bool VerifyTotp(string secretBase32, string code)
    {
        if (!code.All(char.IsDigit))
            return false;
        try
        {
            var totp = new Totp(
                Base32Encoding.ToBytes(secretBase32),
                step: 30,
                totpSize: 6);
            return totp.VerifyTotp(
                DateTime.UtcNow,
                code,
                out _,
                VerificationWindow.RfcSpecifiedNetworkDelay);
        }
        catch
        {
            return false;
        }
    }

    private static DateTimeOffset AsUtcOffset(DateTime value)
    {
        var utcValue = value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : value;

        return new DateTimeOffset(utcValue).ToUniversalTime();
    }
}
