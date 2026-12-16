using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Encodings.Web;

namespace Mso.Api.Services;

public sealed class ResendEmailSender(
    HttpClient httpClient,
    IConfiguration configuration,
    ILogger<ResendEmailSender> logger) : IEmailSender
{
    public Task SendEmailVerificationAsync(
        string email,
        string name,
        string token,
        CancellationToken cancellationToken) =>
        SendAsync(
            email,
            "Confirme seu e-mail — MSO",
            name,
            BuildActionUrl("verifyEmail", token),
            "confirmar seu e-mail",
            cancellationToken);

    public Task SendPasswordResetAsync(
        string email,
        string name,
        string token,
        CancellationToken cancellationToken) =>
        SendAsync(
            email,
            "Redefinição de senha — MSO",
            name,
            BuildActionUrl("resetPassword", token),
            "redefinir sua senha",
            cancellationToken);

    private async Task SendAsync(
        string email,
        string subject,
        string name,
        string actionUrl,
        string action,
        CancellationToken cancellationToken)
    {
        var apiKey = configuration["Resend:ApiKey"];
        var fromEmail = configuration["Resend:FromEmail"];
        var fromName = configuration["Resend:FromName"] ?? "MSO";
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(fromEmail))
            throw new EmailDeliveryException("resend_not_configured");

        var safeName = HtmlEncoder.Default.Encode(name);
        var safeUrl = HtmlEncoder.Default.Encode(actionUrl);
        var requestBody = new
        {
            from = $"{fromName} <{fromEmail}>",
            to = new[] { email },
            subject,
            html = $"<p>Olá {safeName},</p><p>Use o link abaixo para {action} na sua conta MSO:</p>" +
                   $"<p><a href=\"{safeUrl}\">{action}</a></p><p>Se você não solicitou esta ação, ignore esta mensagem.</p>",
            text = $"Olá {name},\n\nUse este link para {action} na sua conta MSO:\n{actionUrl}\n\n" +
                   "Se você não solicitou esta ação, ignore esta mensagem."
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "emails")
        {
            Content = JsonContent.Create(requestBody)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw new EmailDeliveryException("resend_unreachable");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EmailDeliveryException("resend_timeout");
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
                return;

            logger.LogWarning(
                "Resend rejected an email request with HTTP status {StatusCode}.",
                (int)response.StatusCode);
            throw new EmailDeliveryException($"resend_http_{(int)response.StatusCode}");
        }
    }

    private string BuildActionUrl(string parameter, string token)
    {
        var configuredUrl = configuration["App:PublicUrl"];
        if (!Uri.TryCreate(configuredUrl, UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp))
        {
            throw new EmailDeliveryException("app_public_url_not_configured");
        }

        var builder = new UriBuilder(baseUri)
        {
            Query = $"{Uri.EscapeDataString(parameter)}={Uri.EscapeDataString(token)}"
        };
        return builder.Uri.AbsoluteUri;
    }
}
