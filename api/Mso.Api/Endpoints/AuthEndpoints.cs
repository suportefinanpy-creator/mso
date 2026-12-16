using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using OtpNet;
using Mso.Api.Data;
using Mso.Api.Domain;
using Mso.Api.Security;
using Mso.Api.Services;

namespace Mso.Api.Endpoints;

/// <summary>Dados para criar uma conta e um espaço de negócio.</summary>
public sealed record RegisterRequest : IValidatedRequest
{
    [Required, StringLength(120, MinimumLength = 2)]
    public string BusinessName { get; init; } = string.Empty;

    [Required, StringLength(120, MinimumLength = 2)]
    public string Name { get; init; } = string.Empty;

    [Required, EmailAddress, StringLength(254)]
    public string Email { get; init; } = string.Empty;

    [Required, StringLength(200, MinimumLength = 10)]
    public string Password { get; init; } = string.Empty;

    public bool AcceptTerms { get; init; }
}

/// <summary>Informa que a conta foi criada e se o e-mail de confirmação foi enviado.</summary>
public sealed record RegisterResponse(string Email, bool VerificationRequired, bool EmailSent);

/// <summary>Credenciais para autenticar uma conta existente.</summary>
public sealed record LoginRequest : IValidatedRequest
{
    [Required, EmailAddress, StringLength(254)]
    public string Email { get; init; } = string.Empty;

    [Required, StringLength(200)]
    public string Password { get; init; } = string.Empty;

    [StringLength(6, MinimumLength = 6)]
    public string? MfaCode { get; init; }
}

/// <summary>Refresh token usado para renovar a sessão.</summary>
public sealed record RefreshRequest : IValidatedRequest
{
    [Required, StringLength(256)]
    public string RefreshToken { get; init; } = string.Empty;
}

/// <summary>Endereço usado para solicitar novamente uma ação de conta por e-mail.</summary>
public sealed record AccountEmailRequest : IValidatedRequest
{
    [Required, EmailAddress, StringLength(254)]
    public string Email { get; init; } = string.Empty;
}

/// <summary>Token de uso único enviado para confirmar um endereço de e-mail.</summary>
public sealed record VerifyEmailRequest : IValidatedRequest
{
    [Required, StringLength(128, MinimumLength = 40)]
    public string Token { get; init; } = string.Empty;
}

/// <summary>Token de redefinição e nova senha escolhida pelo titular.</summary>
public sealed record ResetPasswordRequest : IValidatedRequest
{
    [Required, StringLength(128, MinimumLength = 40)]
    public string Token { get; init; } = string.Empty;

    [Required, StringLength(200, MinimumLength = 10)]
    public string NewPassword { get; init; } = string.Empty;
}

public static class AuthEndpoints
{
    public static void MapAuth(this WebApplication app)
    {
        var g = app.MapGroup("/api/auth")
            .AddEndpointFilterFactory(RequestValidationFilter.Create)
            .RequireRateLimiting("auth");

        g.MapPost("/register", async (
            RegisterRequest r,
            MsoDbContext db,
            IEmailSender emailSender,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            if (!r.AcceptTerms) return Results.BadRequest(new { error = "É necessário aceitar os Termos e a Política de Privacidade." });
            var pwError = PasswordHasher.Validate(r.Password, r.BusinessName);
            if (pwError != null) return Results.BadRequest(new { error = pwError });

            var email = r.Email.Trim().ToLowerInvariant();
            if (await db.Users.AnyAsync(u => u.Email == email))
                return Results.Conflict(new { error = "Não foi possível concluir o cadastro com esses dados." });

            var tenant = new Tenant { Name = r.BusinessName.Trim() };
            var user = new User
            {
                TenantId = tenant.Id, Name = r.Name.Trim(), Email = email,
                PasswordHash = PasswordHasher.Hash(r.Password), Role = "Admin", ConsentAt = DateTime.UtcNow
            };
            var rawToken = CreateRawToken();
            db.AccountActionTokens.Add(new AccountActionToken
            {
                UserId = user.Id,
                TokenHash = TokenService.Hash(rawToken),
                Purpose = AccountActionPurpose.VerifyEmail,
                ExpiresAt = DateTime.UtcNow.AddHours(24)
            });
            db.Tenants.Add(tenant); db.Users.Add(user);
            db.AuditLogs.Add(new AuditLog { TenantId = tenant.Id, UserId = user.Id, Action = "register" });
            await db.SaveChangesAsync(cancellationToken);

            var logger = loggerFactory.CreateLogger("Mso.Api.Auth");
            var emailSent = await TrySendVerificationAsync(
                emailSender, user, rawToken, logger, cancellationToken);

            return Results.Accepted(value: new RegisterResponse(email, VerificationRequired: true, emailSent));
        })
        .WithName("RegisterAccount")
        .WithSummary("Cria uma conta e inicia a confirmação do e-mail.")
        .Produces<RegisterResponse>(StatusCodes.Status202Accepted)
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status409Conflict);

        g.MapPost("/login", async (
            LoginRequest r,
            MsoDbContext db,
            TokenService tokens,
            CancellationToken cancellationToken) =>
        {
            var email = r.Email.Trim().ToLowerInvariant();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, cancellationToken);
            var invalid = Results.Json(new { error = "E-mail ou senha inválidos." }, statusCode: 401);

            if (user == null) { PasswordHasher.Verify(r.Password, PasswordHasher.Hash("dummy")); return invalid; } // tempo constante
            if (user.LockoutEnd > DateTime.UtcNow)
                return Results.Json(new { error = "Conta temporariamente bloqueada. Tente novamente mais tarde." }, statusCode: 423);

            if (!PasswordHasher.Verify(r.Password, user.PasswordHash))
            {
                user.FailedLogins++;
                if (user.FailedLogins >= 5) { user.LockoutEnd = DateTime.UtcNow.AddMinutes(15); user.FailedLogins = 0; }
                await db.SaveChangesAsync(cancellationToken);
                return invalid;
            }
            if (!user.EmailConfirmed)
                return Results.Json(
                    new { error = "Confirme seu e-mail antes de entrar. Você pode solicitar um novo link de confirmação." },
                    statusCode: StatusCodes.Status403Forbidden);
            if (user.TwoFactorEnabled)
            {
                if (string.IsNullOrWhiteSpace(r.MfaCode))
                    return Results.Json(
                        new { error = "Informe o código de autenticação em duas etapas." },
                        statusCode: StatusCodes.Status428PreconditionRequired);
                if (string.IsNullOrWhiteSpace(user.TwoFactorSecret) ||
                    !VerifyTotp(user.TwoFactorSecret, r.MfaCode))
                    return Results.Json(
                        new { error = "Código de autenticação em duas etapas inválido." },
                        statusCode: StatusCodes.Status401Unauthorized);
            }

            user.FailedLogins = 0; user.LockoutEnd = null;
            var tenant = await db.Tenants.FirstAsync(t => t.Id == user.TenantId, cancellationToken);
            db.AuditLogs.Add(new AuditLog { TenantId = tenant.Id, UserId = user.Id, Action = "login" });
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(await tokens.IssueAsync(user, tenant, cancellationToken));
        })
        .WithName("LoginAccount")
        .WithSummary("Autentica uma conta com e-mail confirmado.")
        .Produces<AuthResult>()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status423Locked);

        g.MapPost("/refresh", async (
            RefreshRequest r,
            MsoDbContext db,
            TokenService tokens,
            CancellationToken cancellationToken) =>
        {
            var hash = TokenService.Hash(r.RefreshToken);
            var rt = await db.RefreshTokens.FirstOrDefaultAsync(x => x.TokenHash == hash, cancellationToken);
            if (rt == null || rt.RevokedAt != null || rt.ExpiresAt < DateTime.UtcNow) return Results.Unauthorized();
            rt.RevokedAt = DateTime.UtcNow; // rotação: cada refresh token vale uma vez
            var user = await db.Users.FirstAsync(u => u.Id == rt.UserId, cancellationToken);
            var tenant = await db.Tenants.FirstAsync(t => t.Id == user.TenantId, cancellationToken);
            return Results.Ok(await tokens.IssueAsync(user, tenant, cancellationToken));
        })
        .WithName("RefreshAccountSession")
        .WithSummary("Rotaciona um refresh token válido.")
        .Produces<AuthResult>()
        .Produces(StatusCodes.Status401Unauthorized);

        g.MapPost("/verify-email", async (
            VerifyEmailRequest request,
            MsoDbContext db,
            CancellationToken cancellationToken) =>
        {
            var now = DateTime.UtcNow;
            var tokenHash = TokenService.Hash(request.Token);
            var actionToken = await db.AccountActionTokens.AsNoTracking()
                .Where(x => x.TokenHash == tokenHash &&
                            x.Purpose == AccountActionPurpose.VerifyEmail &&
                            x.UsedAt == null &&
                            x.ExpiresAt > now)
                .Select(x => new { x.Id, x.UserId })
                .FirstOrDefaultAsync(cancellationToken);
            if (actionToken is null)
                return Results.BadRequest(new { error = "O link de confirmação é inválido ou expirou." });

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var consumed = await db.AccountActionTokens
                .Where(x => x.Id == actionToken.Id && x.UsedAt == null && x.ExpiresAt > now)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.UsedAt, now), cancellationToken);
            if (consumed != 1)
                return Results.BadRequest(new { error = "O link de confirmação é inválido ou expirou." });

            var user = await db.Users.FirstOrDefaultAsync(
                x => x.Id == actionToken.UserId,
                cancellationToken);
            if (user is null)
                return Results.BadRequest(new { error = "O link de confirmação é inválido ou expirou." });

            user.EmailConfirmed = true;
            db.AuditLogs.Add(new AuditLog
            {
                TenantId = user.TenantId,
                UserId = user.Id,
                Action = "verify_email"
            });
            await db.AccountActionTokens
                .Where(x => x.UserId == user.Id &&
                            x.Purpose == AccountActionPurpose.VerifyEmail &&
                            x.Id != actionToken.Id)
                .ExecuteDeleteAsync(cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        })
        .WithName("VerifyAccountEmail")
        .WithSummary("Confirma o endereço de e-mail com um token de uso único.")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status400BadRequest);

        g.MapPost("/resend-verification", async (
            AccountEmailRequest request,
            MsoDbContext db,
            IEmailSender emailSender,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var email = request.Email.Trim().ToLowerInvariant();
            var user = await db.Users.FirstOrDefaultAsync(
                x => x.Email == email && !x.EmailConfirmed,
                cancellationToken);
            if (user is not null)
            {
                var rawToken = await CreateActionTokenAsync(
                    db, user.Id, AccountActionPurpose.VerifyEmail, TimeSpan.FromHours(24), cancellationToken);
                var logger = loggerFactory.CreateLogger("Mso.Api.Auth");
                await TrySendVerificationAsync(emailSender, user, rawToken, logger, cancellationToken);
            }

            return Results.Accepted(value: new
            {
                message = "Se existir uma conta pendente para esse e-mail, enviaremos um novo link."
            });
        })
        .WithName("ResendAccountVerification")
        .WithSummary("Reenvia a confirmação sem revelar se o e-mail está cadastrado.")
        .Produces(StatusCodes.Status202Accepted)
        .ProducesValidationProblem();

        g.MapPost("/forgot-password", async (
            AccountEmailRequest request,
            MsoDbContext db,
            IEmailSender emailSender,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var email = request.Email.Trim().ToLowerInvariant();
            var user = await db.Users.FirstOrDefaultAsync(
                x => x.Email == email && x.EmailConfirmed,
                cancellationToken);
            if (user is not null)
            {
                var rawToken = await CreateActionTokenAsync(
                    db, user.Id, AccountActionPurpose.ResetPassword, TimeSpan.FromHours(1), cancellationToken);
                var logger = loggerFactory.CreateLogger("Mso.Api.Auth");
                await TrySendPasswordResetAsync(emailSender, user, rawToken, logger, cancellationToken);
            }

            return Results.Accepted(value: new
            {
                message = "Se existir uma conta confirmada para esse e-mail, enviaremos instruções de redefinição."
            });
        })
        .WithName("RequestPasswordReset")
        .WithSummary("Solicita a redefinição sem revelar se o e-mail está cadastrado.")
        .Produces(StatusCodes.Status202Accepted)
        .ProducesValidationProblem();

        g.MapPost("/reset-password", async (
            ResetPasswordRequest request,
            MsoDbContext db,
            CancellationToken cancellationToken) =>
        {
            var now = DateTime.UtcNow;
            var tokenHash = TokenService.Hash(request.Token);
            var actionToken = await db.AccountActionTokens.AsNoTracking()
                .Where(x => x.TokenHash == tokenHash &&
                            x.Purpose == AccountActionPurpose.ResetPassword &&
                            x.UsedAt == null &&
                            x.ExpiresAt > now)
                .Select(x => new { x.Id, x.UserId })
                .FirstOrDefaultAsync(cancellationToken);
            if (actionToken is null)
                return Results.BadRequest(new { error = "O link de redefinição é inválido ou expirou." });

            var user = await db.Users.FirstOrDefaultAsync(
                x => x.Id == actionToken.UserId,
                cancellationToken);
            if (user is null)
                return Results.BadRequest(new { error = "O link de redefinição é inválido ou expirou." });

            var tenant = await db.Tenants.FirstOrDefaultAsync(
                x => x.Id == user.TenantId,
                cancellationToken);
            if (tenant is null)
                return Results.BadRequest(new { error = "O link de redefinição é inválido ou expirou." });

            var passwordError = PasswordHasher.Validate(request.NewPassword, tenant.Name);
            if (passwordError is not null)
                return Results.BadRequest(new { error = passwordError });

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var consumed = await db.AccountActionTokens
                .Where(x => x.Id == actionToken.Id && x.UsedAt == null && x.ExpiresAt > now)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.UsedAt, now), cancellationToken);
            if (consumed != 1)
                return Results.BadRequest(new { error = "O link de redefinição é inválido ou expirou." });

            user.PasswordHash = PasswordHasher.Hash(request.NewPassword);
            user.FailedLogins = 0;
            user.LockoutEnd = null;
            await db.RefreshTokens
                .Where(x => x.UserId == user.Id && x.RevokedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.RevokedAt, now), cancellationToken);
            await db.AccountActionTokens
                .Where(x => x.UserId == user.Id &&
                            x.Purpose == AccountActionPurpose.ResetPassword &&
                            x.Id != actionToken.Id)
                .ExecuteDeleteAsync(cancellationToken);
            db.AuditLogs.Add(new AuditLog
            {
                TenantId = user.TenantId,
                UserId = user.Id,
                Action = "reset_password"
            });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Results.NoContent();
        })
        .WithName("ResetAccountPassword")
        .WithSummary("Redefine a senha com um token de uso único e revoga as sessões.")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status400BadRequest)
        .ProducesValidationProblem();
    }

    private static string CreateRawToken() =>
        WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    private static bool VerifyTotp(string secretBase32, string code)
    {
        if (!code.All(char.IsDigit))
            return false;

        try
        {
            var secret = Base32Encoding.ToBytes(secretBase32);
            var totp = new Totp(secret, step: 30, totpSize: 6);
            return totp.VerifyTotp(DateTime.UtcNow, code, out _, VerificationWindow.RfcSpecifiedNetworkDelay);
        }
        catch
        {
            return false;
        }
    }

    private static async Task<string> CreateActionTokenAsync(
        MsoDbContext db,
        Guid userId,
        AccountActionPurpose purpose,
        TimeSpan lifetime,
        CancellationToken cancellationToken)
    {
        await db.AccountActionTokens
            .Where(x => x.UserId == userId && x.Purpose == purpose && x.UsedAt == null)
            .ExecuteDeleteAsync(cancellationToken);

        var rawToken = CreateRawToken();
        db.AccountActionTokens.Add(new AccountActionToken
        {
            UserId = userId,
            TokenHash = TokenService.Hash(rawToken),
            Purpose = purpose,
            ExpiresAt = DateTime.UtcNow.Add(lifetime)
        });
        await db.SaveChangesAsync(cancellationToken);
        return rawToken;
    }

    private static async Task<bool> TrySendVerificationAsync(
        IEmailSender emailSender,
        User user,
        string rawToken,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            await emailSender.SendEmailVerificationAsync(
                user.Email, user.Name, rawToken, cancellationToken);
            return true;
        }
        catch (EmailDeliveryException exception)
        {
            logger.LogError(
                "Could not send account verification email. Reason code: {ReasonCode}.",
                exception.ReasonCode);
            return false;
        }
    }

    private static async Task TrySendPasswordResetAsync(
        IEmailSender emailSender,
        User user,
        string rawToken,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            await emailSender.SendPasswordResetAsync(
                user.Email, user.Name, rawToken, cancellationToken);
        }
        catch (EmailDeliveryException exception)
        {
            logger.LogError(
                "Could not send password reset email. Reason code: {ReasonCode}.",
                exception.ReasonCode);
        }
    }
}
