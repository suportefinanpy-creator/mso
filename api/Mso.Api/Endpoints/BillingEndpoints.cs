using System.ComponentModel.DataAnnotations;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Mso.Api.Data;
using Mso.Api.Domain;
using Mso.Api.Security;
using Npgsql;

namespace Mso.Api.Endpoints;

/// <summary>Dados para iniciar uma assinatura MSO.</summary>
public sealed record CreateSubscriptionRequest : IValidatedRequest
{
    [Required]
    public string Plan { get; init; } = string.Empty;

    [Required]
    public string Cycle { get; init; } = string.Empty;
}

public static class BillingEndpoints
{
    private const string WebhookEventIndex = "IX_BillingWebhookEvents_EventId";

    public static void MapBilling(this WebApplication app)
    {
        app.MapPost("/api/billing/subscription", async (
            CreateSubscriptionRequest request,
            MsoDbContext db,
            TenantContext tenantContext,
            IConfiguration configuration,
            IHttpClientFactory httpClientFactory,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            if (!TryResolvePlan(request, out var plan, out var cycle, out var amount, out var title))
                return Results.BadRequest(new { error = "Plano ou ciclo de cobrança inválido." });

            var accessToken = configuration["MercadoPago:AccessToken"];
            var publicUri = ParseHttpsUrl(configuration["App:PublicUrl"]);
            var notificationUri = ParseHttpsUrl(configuration["MercadoPago:WebhookUrl"]);
            if (string.IsNullOrWhiteSpace(accessToken))
                return Results.Json(
                    new { error = "A integração de cobrança ainda não está configurada." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            if (publicUri is null || notificationUri is null)
                return Results.Json(
                    new { error = "Configure as URLs HTTPS públicas do MSO e do webhook." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);

            var tenant = await db.Tenants.FirstOrDefaultAsync(
                x => x.Id == tenantContext.TenantId,
                cancellationToken);
            if (tenant is null)
                return Results.NotFound();

            if (tenant.BillingStatus == BillingStatus.Active || tenant.Plan != Plan.Free)
                return Results.Conflict(new { error = "Cancele a assinatura atual antes de iniciar outra." });
            if (tenant.BillingStatus == BillingStatus.PastDue)
                return Results.Conflict(new { error = "Cancele a assinatura pendente antes de iniciar outra." });

            if (tenant.BillingStatus == BillingStatus.Pending)
            {
                if (tenant.BillingPendingPlan != plan || tenant.BillingCycle != cycle)
                    return Results.Conflict(new { error = "Conclua ou cancele a solicitação de assinatura atual primeiro." });
                if (!string.IsNullOrWhiteSpace(tenant.BillingCheckoutUrl))
                    return Results.Ok(new { initPoint = tenant.BillingCheckoutUrl, status = "Pending" });
            }
            else
            {
                tenant.BillingStatus = BillingStatus.Pending;
                tenant.BillingPendingPlan = plan;
                tenant.BillingCycle = cycle;
                tenant.BillingProviderReference = null;
                tenant.BillingCheckoutUrl = null;
                tenant.BillingRequestId = Guid.NewGuid().ToString();
            }

            if (string.IsNullOrWhiteSpace(tenant.BillingRequestId))
                tenant.BillingRequestId = Guid.NewGuid().ToString();

            var user = await db.Users.FirstOrDefaultAsync(
                x => x.Id == tenantContext.UserId && x.TenantId == tenant.Id,
                cancellationToken);
            if (user is null)
                return Results.NotFound();

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict(new { error = "Já existe uma solicitação de assinatura em andamento." });
            }

            var body = new Dictionary<string, object?>
            {
                ["reason"] = title,
                ["external_reference"] = tenant.Id.ToString(),
                ["payer_email"] = user.Email,
                ["back_url"] = new Uri(publicUri, "/?billing=return").AbsoluteUri,
                ["notification_url"] = notificationUri.AbsoluteUri,
                ["status"] = "pending",
                ["auto_recurring"] = new Dictionary<string, object>
                {
                    ["frequency"] = cycle == BillingCycle.Annual ? 12 : 1,
                    ["frequency_type"] = "months",
                    ["transaction_amount"] = amount,
                    ["currency_id"] = "BRL"
                }
            };

            var client = httpClientFactory.CreateClient("MercadoPago");
            using var providerRequest = new HttpRequestMessage(HttpMethod.Post, "preapproval");
            providerRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            providerRequest.Headers.Add("X-Idempotency-Key", tenant.BillingRequestId);
            providerRequest.Content = JsonContent.Create(body);

            var logger = loggerFactory.CreateLogger("Mso.Billing");
            HttpResponseMessage providerResponse;
            try
            {
                providerResponse = await client.SendAsync(providerRequest, cancellationToken);
            }
            catch (HttpRequestException exception)
            {
                logger.LogWarning(exception, "Mercado Pago subscription creation request failed.");
                return Results.Json(
                    new { error = "Não foi possível iniciar a assinatura no provedor. Tente novamente." },
                    statusCode: StatusCodes.Status502BadGateway);
            }

            using (providerResponse)
            {
                if (!providerResponse.IsSuccessStatusCode)
                {
                    logger.LogWarning(
                        "Mercado Pago rejected subscription creation with status {StatusCode}.",
                        (int)providerResponse.StatusCode);
                    return Results.Json(
                        new { error = "O provedor recusou a criação da assinatura." },
                        statusCode: StatusCodes.Status502BadGateway);
                }

                MercadoPagoSubscription? subscription;
                try
                {
                    subscription = await providerResponse.Content.ReadFromJsonAsync<MercadoPagoSubscription>(
                        cancellationToken: cancellationToken);
                }
                catch (JsonException exception)
                {
                    logger.LogWarning(exception, "Mercado Pago returned an invalid subscription response.");
                    return Results.Json(
                        new { error = "O provedor retornou uma resposta inválida." },
                        statusCode: StatusCodes.Status502BadGateway);
                }

                if (subscription is null ||
                    string.IsNullOrWhiteSpace(subscription.Id) ||
                    !IsMercadoPagoCheckoutUrl(subscription.InitPoint))
                    return Results.Json(
                        new { error = "O provedor não retornou o checkout da assinatura." },
                        statusCode: StatusCodes.Status502BadGateway);

                tenant.BillingProviderReference = subscription.Id;
                tenant.BillingCheckoutUrl = subscription.InitPoint;
                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateConcurrencyException exception)
                {
                    logger.LogInformation(exception, "Subscription state changed while checkout was being created.");
                    return Results.Conflict(new { error = "O status da assinatura mudou. Atualize a página e confira novamente." });
                }

                return Results.Ok(new { initPoint = subscription.InitPoint, status = "Pending" });
            }
        })
        .RequireAuthorization()
        .WithName("CreateBillingSubscription")
        .WithSummary("Cria uma assinatura recorrente pendente no Mercado Pago.")
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status503ServiceUnavailable);

        app.MapPost("/api/billing/cancel", async (
            MsoDbContext db,
            TenantContext tenantContext,
            IConfiguration configuration,
            IHttpClientFactory httpClientFactory,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var tenant = await db.Tenants.FirstOrDefaultAsync(
                x => x.Id == tenantContext.TenantId,
                cancellationToken);
            if (tenant is null)
                return Results.NotFound();
            if (tenant.BillingStatus is not (BillingStatus.Active or BillingStatus.Pending or BillingStatus.PastDue))
                return Results.Conflict(new { error = "Não há uma assinatura para cancelar." });

            var providerReference = tenant.BillingProviderReference;
            if (!string.IsNullOrWhiteSpace(providerReference))
            {
                var accessToken = configuration["MercadoPago:AccessToken"];
                if (string.IsNullOrWhiteSpace(accessToken))
                    return Results.Json(
                        new { error = "A integração de cobrança ainda não está configurada." },
                        statusCode: StatusCodes.Status503ServiceUnavailable);

                var client = httpClientFactory.CreateClient("MercadoPago");
                using var providerRequest = new HttpRequestMessage(
                    HttpMethod.Put,
                    $"preapproval/{Uri.EscapeDataString(providerReference)}");
                providerRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                providerRequest.Content = JsonContent.Create(new { status = "cancelled" });

                var logger = loggerFactory.CreateLogger("Mso.Billing");
                HttpResponseMessage providerResponse;
                try
                {
                    providerResponse = await client.SendAsync(providerRequest, cancellationToken);
                }
                catch (HttpRequestException exception)
                {
                    logger.LogWarning(exception, "Mercado Pago subscription cancellation request failed.");
                    return Results.Json(
                        new { error = "Não foi possível cancelar a assinatura no provedor." },
                        statusCode: StatusCodes.Status502BadGateway);
                }

                using (providerResponse)
                {
                    if (!providerResponse.IsSuccessStatusCode)
                    {
                        logger.LogWarning(
                            "Mercado Pago rejected subscription cancellation with status {StatusCode}.",
                            (int)providerResponse.StatusCode);
                        return Results.Json(
                            new { error = "O provedor não confirmou o cancelamento da assinatura." },
                            statusCode: StatusCodes.Status502BadGateway);
                    }

                    MercadoPagoSubscription? subscription;
                    try
                    {
                        subscription = await providerResponse.Content.ReadFromJsonAsync<MercadoPagoSubscription>(
                            cancellationToken: cancellationToken);
                    }
                    catch (JsonException exception)
                    {
                        logger.LogWarning(exception, "Mercado Pago returned an invalid cancellation response.");
                        return Results.Json(
                            new { error = "O provedor retornou uma resposta inválida ao cancelar." },
                            statusCode: StatusCodes.Status502BadGateway);
                    }

                    if (!string.Equals(subscription?.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
                        return Results.Json(
                            new { error = "O provedor não confirmou o cancelamento da assinatura." },
                            statusCode: StatusCodes.Status502BadGateway);
                }
            }

            CancelLocalSubscription(tenant);
            db.AuditLogs.Add(new AuditLog
            {
                TenantId = tenant.Id,
                UserId = tenantContext.UserId,
                Action = "cancel_subscription"
            });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException exception)
            {
                loggerFactory.CreateLogger("Mso.Billing")
                    .LogInformation(exception, "Subscription changed while cancellation was being finalized.");
                await db.Entry(tenant).ReloadAsync(cancellationToken);
                if (tenant.BillingStatus != BillingStatus.Cancelled)
                    return Results.Conflict(new { error = "O status mudou durante o cancelamento. Atualize e tente novamente." });
            }
            return Results.NoContent();
        })
        .RequireAuthorization()
        .WithName("CancelBillingSubscription")
        .WithSummary("Cancela a assinatura atual no Mercado Pago.")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status503ServiceUnavailable);

        app.MapPost("/api/billing/webhook", async (
            HttpRequest httpRequest,
            MsoDbContext db,
            IConfiguration configuration,
            IHttpClientFactory httpClientFactory,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var secret = configuration["MercadoPago:WebhookSecret"];
            if (string.IsNullOrWhiteSpace(secret))
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            if (!IsValidWebhookSignature(httpRequest, secret))
                return Results.Unauthorized();

            MercadoPagoWebhook? payload;
            try
            {
                payload = await httpRequest.ReadFromJsonAsync<MercadoPagoWebhook>(
                    cancellationToken: cancellationToken);
            }
            catch (JsonException)
            {
                return Results.BadRequest();
            }

            var eventType = payload?.Type ?? httpRequest.Query["type"].FirstOrDefault();
            var resourceId = payload?.Data?.Id.GetStringValue();
            if (string.IsNullOrWhiteSpace(eventType) || string.IsNullOrWhiteSpace(resourceId))
                return Results.BadRequest();
            if (eventType is not ("subscription_preapproval" or "subscription_authorized_payment"))
                return Results.Ok();

            var eventId = payload!.Id.GetStringValue();
            if (!string.IsNullOrWhiteSpace(eventId) &&
                await db.BillingWebhookEvents.AnyAsync(x => x.EventId == $"mp:{eventId}", cancellationToken))
                return Results.Ok();

            var accessToken = configuration["MercadoPago:AccessToken"];
            if (string.IsNullOrWhiteSpace(accessToken))
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

            var logger = loggerFactory.CreateLogger("Mso.Billing");
            var client = httpClientFactory.CreateClient("MercadoPago");
            Tenant? tenant;
            string? nextPaymentDate = null;
            var paymentStatus = string.Empty;
            MercadoPagoSubscription? subscription;

            if (eventType == "subscription_preapproval")
            {
                try
                {
                    subscription = await GetProviderResourceAsync<MercadoPagoSubscription>(
                        client,
                        accessToken,
                        $"preapproval/{Uri.EscapeDataString(resourceId)}",
                        cancellationToken);
                }
                catch (HttpRequestException exception)
                {
                    logger.LogWarning(exception, "Could not retrieve Mercado Pago subscription webhook resource.");
                    return Results.StatusCode(StatusCodes.Status502BadGateway);
                }
                catch (JsonException exception)
                {
                    logger.LogWarning(exception, "Mercado Pago returned invalid subscription webhook data.");
                    return Results.StatusCode(StatusCodes.Status502BadGateway);
                }

                if (subscription is null || subscription.Id != resourceId)
                    return Results.StatusCode(StatusCodes.Status502BadGateway);

                tenant = await FindMatchingTenantAsync(db, subscription, cancellationToken);
                nextPaymentDate = subscription.NextPaymentDate;
                if (tenant is not null)
                    ApplyProviderSubscriptionStatus(tenant, subscription, paymentApproved: false);
            }
            else
            {
                MercadoPagoAuthorizedPayment? charge;
                try
                {
                    charge = await GetProviderResourceAsync<MercadoPagoAuthorizedPayment>(
                        client,
                        accessToken,
                        $"authorized_payments/{Uri.EscapeDataString(resourceId)}",
                        cancellationToken);
                }
                catch (HttpRequestException exception)
                {
                    logger.LogWarning(exception, "Could not retrieve Mercado Pago charge webhook resource.");
                    return Results.StatusCode(StatusCodes.Status502BadGateway);
                }
                catch (JsonException exception)
                {
                    logger.LogWarning(exception, "Mercado Pago returned invalid charge webhook data.");
                    return Results.StatusCode(StatusCodes.Status502BadGateway);
                }

                if (charge is null || charge.Id.GetStringValue() != resourceId ||
                    string.IsNullOrWhiteSpace(charge.PreapprovalId))
                    return Results.StatusCode(StatusCodes.Status502BadGateway);

                try
                {
                    subscription = await GetProviderResourceAsync<MercadoPagoSubscription>(
                        client,
                        accessToken,
                        $"preapproval/{Uri.EscapeDataString(charge.PreapprovalId)}",
                        cancellationToken);
                }
                catch (HttpRequestException exception)
                {
                    logger.LogWarning(exception, "Could not retrieve subscription for Mercado Pago charge.");
                    return Results.StatusCode(StatusCodes.Status502BadGateway);
                }
                catch (JsonException exception)
                {
                    logger.LogWarning(exception, "Mercado Pago returned invalid subscription data for a charge.");
                    return Results.StatusCode(StatusCodes.Status502BadGateway);
                }

                if (subscription is null || subscription.Id != charge.PreapprovalId)
                    return Results.StatusCode(StatusCodes.Status502BadGateway);

                tenant = await FindMatchingTenantAsync(db, subscription, cancellationToken);
                nextPaymentDate = subscription.NextPaymentDate;
                paymentStatus = charge.Payment?.Status ?? charge.Summarized ?? charge.Status ?? string.Empty;
                if (tenant is not null)
                {
                    if (string.Equals(paymentStatus, "approved", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(paymentStatus, "accredited", StringComparison.OrdinalIgnoreCase))
                    {
                        ApplyProviderSubscriptionStatus(tenant, subscription, paymentApproved: true);
                    }
                    else if (IsFailedPayment(paymentStatus))
                    {
                        tenant.BillingPendingPlan = tenant.Plan == Plan.Free
                            ? tenant.BillingPendingPlan
                            : tenant.Plan;
                        tenant.Plan = Plan.Free;
                        tenant.BillingStatus = BillingStatus.PastDue;
                        tenant.BillingCheckoutUrl = null;
                        tenant.BillingCurrentPeriodEnd = null;
                    }
                }
            }

            var receivedAt = DateTime.UtcNow;
            var eventRecord = new BillingWebhookEvent
            {
                EventId = string.IsNullOrWhiteSpace(eventId)
                    ? $"missing:{Guid.NewGuid():N}"
                    : $"mp:{eventId}",
                Type = eventType,
                ResourceId = resourceId,
                TenantId = tenant?.Id,
                ReceivedAt = receivedAt
            };
            db.BillingWebhookEvents.Add(eventRecord);

            if (tenant is not null && !string.IsNullOrWhiteSpace(nextPaymentDate) &&
                DateTimeOffset.TryParse(nextPaymentDate, out var periodEnd) &&
                tenant.BillingStatus == BillingStatus.Active)
                tenant.BillingCurrentPeriodEnd = periodEnd.UtcDateTime;

            if (tenant is not null &&
                eventType == "subscription_authorized_payment" &&
                (string.Equals(paymentStatus, "approved", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(paymentStatus, "accredited", StringComparison.OrdinalIgnoreCase) ||
                 IsFailedPayment(paymentStatus)))
            {
                db.AuditLogs.Add(new AuditLog
                {
                    TenantId = tenant.Id,
                    Action = IsFailedPayment(paymentStatus)
                        ? "subscription_payment_failed"
                        : "subscription_payment_approved"
                });
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (IsDuplicateWebhookEvent(exception))
            {
                logger.LogInformation("Ignored duplicate Mercado Pago webhook event {EventId}.", eventRecord.EventId);
            }
            catch (DbUpdateConcurrencyException exception)
            {
                logger.LogWarning(exception, "Subscription changed while a Mercado Pago webhook was being processed.");
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            return Results.Ok();
        })
        .AllowAnonymous()
        .WithName("MercadoPagoWebhook")
        .WithSummary("Recebe e valida notificações de assinaturas e cobranças do Mercado Pago.")
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status503ServiceUnavailable);
    }

    private static bool TryResolvePlan(
        CreateSubscriptionRequest request,
        out Plan plan,
        out BillingCycle cycle,
        out decimal amount,
        out string title)
    {
        plan = request.Plan.Trim().ToLowerInvariant() switch
        {
            "plus" => Plan.Plus,
            "professional" => Plan.Professional,
            _ => Plan.Free
        };
        cycle = request.Cycle.Trim().ToLowerInvariant() switch
        {
            "monthly" => BillingCycle.Monthly,
            "annual" => BillingCycle.Annual,
            _ => (BillingCycle)(-1)
        };
        amount = plan switch
        {
            Plan.Plus => 99m,
            Plan.Professional => 150m,
            _ => 0m
        };
        title = $"{(plan == Plan.Plus ? "MSO Plus" : "MSO Professional")} - " +
                (cycle == BillingCycle.Annual ? "anual" : "mensal");
        return plan != Plan.Free && Enum.IsDefined(cycle) && amount > 0;
    }

    private static async Task<T?> GetProviderResourceAsync<T>(
        HttpClient client,
        string accessToken,
        string path,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                "Mercado Pago resource lookup failed.",
                null,
                response.StatusCode);
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: cancellationToken);
    }

    private static async Task<Tenant?> FindMatchingTenantAsync(
        MsoDbContext db,
        MercadoPagoSubscription subscription,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(subscription.ExternalReference, out var tenantId))
            return null;

        return await db.Tenants.FirstOrDefaultAsync(
            x => x.Id == tenantId && x.BillingProviderReference == subscription.Id,
            cancellationToken);
    }

    private static void ApplyProviderSubscriptionStatus(
        Tenant tenant,
        MercadoPagoSubscription subscription,
        bool paymentApproved)
    {
        switch (subscription.Status?.ToLowerInvariant())
        {
            case "authorized":
                tenant.BillingCheckoutUrl = null;
                tenant.BillingRequestId = null;
                if (paymentApproved && tenant.BillingPendingPlan is { } pendingPlan)
                {
                    tenant.Plan = pendingPlan;
                    tenant.BillingPendingPlan = null;
                }
                if (tenant.Plan != Plan.Free)
                    tenant.BillingStatus = BillingStatus.Active;
                else
                    tenant.BillingStatus = BillingStatus.Pending;
                break;
            case "pending":
                if (tenant.Plan == Plan.Free)
                    tenant.BillingStatus = BillingStatus.Pending;
                break;
            case "cancelled":
            case "canceled":
                CancelLocalSubscription(tenant);
                break;
            case "paused":
                tenant.BillingPendingPlan = tenant.Plan == Plan.Free
                    ? tenant.BillingPendingPlan
                    : tenant.Plan;
                tenant.Plan = Plan.Free;
                tenant.BillingStatus = BillingStatus.PastDue;
                tenant.BillingCheckoutUrl = null;
                tenant.BillingCurrentPeriodEnd = null;
                break;
        }
    }

    private static void CancelLocalSubscription(Tenant tenant)
    {
        tenant.Plan = Plan.Free;
        tenant.BillingPendingPlan = null;
        tenant.BillingStatus = BillingStatus.Cancelled;
        tenant.BillingProviderReference = null;
        tenant.BillingCheckoutUrl = null;
        tenant.BillingRequestId = null;
        tenant.BillingCurrentPeriodEnd = null;
    }

    private static bool IsFailedPayment(string status) =>
        status.Equals("rejected", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("cancelled", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("canceled", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("cc_rejected", StringComparison.OrdinalIgnoreCase);

    private static Uri? ParseHttpsUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (!value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            value = $"https://{value}";
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
               uri.Scheme == Uri.UriSchemeHttps
            ? uri
            : null;
    }

    private static bool IsMercadoPagoCheckoutUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        (uri.Host.Equals("mercadopago.com.br", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".mercadopago.com.br", StringComparison.OrdinalIgnoreCase));

    private static bool IsDuplicateWebhookEvent(DbUpdateException exception) =>
        exception.GetBaseException() is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: WebhookEventIndex
        };

    private static bool IsValidWebhookSignature(HttpRequest request, string secret)
    {
        var signature = request.Headers["x-signature"].FirstOrDefault();
        var requestId = request.Headers["x-request-id"].FirstOrDefault();
        var dataId = request.Query["data.id"].FirstOrDefault()
                     ?? request.Query["id"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(signature) ||
            string.IsNullOrWhiteSpace(requestId) ||
            string.IsNullOrWhiteSpace(dataId))
            return false;

        string? timestamp = null;
        string? signatureHash = null;
        foreach (var part in signature.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var keyValue = part.Split('=', 2);
            if (keyValue.Length != 2)
                continue;
            if (keyValue[0].Trim().Equals("ts", StringComparison.OrdinalIgnoreCase))
                timestamp = keyValue[1].Trim();
            if (keyValue[0].Trim().Equals("v1", StringComparison.OrdinalIgnoreCase))
                signatureHash = keyValue[1].Trim();
        }
        if (string.IsNullOrWhiteSpace(timestamp) || string.IsNullOrWhiteSpace(signatureHash))
            return false;

        var manifest = $"id:{dataId.ToLowerInvariant()};request-id:{requestId};ts:{timestamp};";
        var computed = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes(manifest));
        try
        {
            var supplied = Convert.FromHexString(signatureHash);
            return supplied.Length == computed.Length &&
                   CryptographicOperations.FixedTimeEquals(computed, supplied);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private sealed record MercadoPagoWebhook(
        [property: JsonPropertyName("id")] JsonElement Id,
        [property: JsonPropertyName("type")] string? Type,
        [property: JsonPropertyName("data")] MercadoPagoWebhookData? Data);

    private sealed record MercadoPagoWebhookData(
        [property: JsonPropertyName("id")] JsonElement Id);

    private sealed record MercadoPagoSubscription(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("init_point")] string? InitPoint,
        [property: JsonPropertyName("external_reference")] string? ExternalReference,
        [property: JsonPropertyName("next_payment_date")] string? NextPaymentDate);

    private sealed record MercadoPagoAuthorizedPayment(
        [property: JsonPropertyName("id")] JsonElement Id,
        [property: JsonPropertyName("preapproval_id")] string? PreapprovalId,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("summarized")] string? Summarized,
        [property: JsonPropertyName("payment")] MercadoPagoPayment? Payment);

    private sealed record MercadoPagoPayment(
        [property: JsonPropertyName("status")] string? Status);

    private static string? GetStringValue(this JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
}
