namespace Mso.Api.Services;

public interface IEmailSender
{
    Task SendEmailVerificationAsync(
        string email,
        string name,
        string token,
        CancellationToken cancellationToken);

    Task SendPasswordResetAsync(
        string email,
        string name,
        string token,
        CancellationToken cancellationToken);
}
