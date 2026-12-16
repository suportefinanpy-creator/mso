using Microsoft.AspNetCore.Diagnostics;

namespace Mso.Api.Middleware;

internal sealed class BadHttpRequestExceptionHandler(
    ILogger<BadHttpRequestExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not BadHttpRequestException badRequest)
            return false;

        var statusCode = badRequest.StatusCode == StatusCodes.Status413PayloadTooLarge
            ? StatusCodes.Status413PayloadTooLarge
            : StatusCodes.Status400BadRequest;
        var title = statusCode == StatusCodes.Status413PayloadTooLarge
            ? "Payload Too Large"
            : "Bad Request";

        logger.LogInformation("Rejected an invalid HTTP request with status {StatusCode}.", statusCode);
        httpContext.Response.StatusCode = statusCode;
        await Results.Problem(
            statusCode: statusCode,
            title: title,
            detail: "The request body is missing or invalid.",
            instance: httpContext.Request.Path).ExecuteAsync(httpContext);

        return true;
    }
}
