namespace Mso.Api.Services;

public sealed class EmailDeliveryException(string reasonCode) : Exception(reasonCode)
{
    public string ReasonCode { get; } = reasonCode;
}
