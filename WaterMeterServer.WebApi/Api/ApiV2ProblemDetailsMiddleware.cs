using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace WaterMeterServer.WebApi;

public sealed class ApiV2ProblemDetailsMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api/v2", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        var originalBody = context.Response.Body;
        await using var bufferedBody = new MemoryStream();
        context.Response.Body = bufferedBody;
        try
        {
            await next(context);
            if (context.Response.StatusCode < StatusCodes.Status400BadRequest ||
                context.Response.ContentType?.StartsWith("application/problem+json", StringComparison.OrdinalIgnoreCase) == true)
            {
                bufferedBody.Position = 0;
                await bufferedBody.CopyToAsync(originalBody, context.RequestAborted);
                return;
            }

            string? detail = null;
            string? code = null;
            JsonElement? errors = null;
            if (bufferedBody.Length > 0)
            {
                bufferedBody.Position = 0;
                try
                {
                    using var document = await JsonDocument.ParseAsync(bufferedBody, cancellationToken: context.RequestAborted);
                    if (document.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        detail = ReadString(document.RootElement, "detail") ?? ReadString(document.RootElement, "message");
                        code = ReadString(document.RootElement, "code");
                        if (document.RootElement.TryGetProperty("errors", out var errorsElement)) errors = errorsElement.Clone();
                    }
                    else if (document.RootElement.ValueKind == JsonValueKind.String)
                    {
                        detail = document.RootElement.GetString();
                    }
                }
                catch (JsonException)
                {
                    // Keep a generic detail rather than exposing arbitrary non-JSON response bodies.
                }
            }

            int status = context.Response.StatusCode;
            code ??= StatusCodeCode(status);
            context.Response.Body = originalBody;
            context.Response.ContentLength = null;
            context.Response.ContentType = "application/problem+json";
            var extensions = new Dictionary<string, object?>
            {
                ["code"] = code,
                ["traceId"] = context.TraceIdentifier
            };
            if (errors is JsonElement value) extensions["errors"] = value;
            await Results.Problem(
                detail: detail,
                statusCode: status,
                title: StatusTitle(status),
                instance: context.Request.Path,
                extensions: extensions).ExecuteAsync(context);
        }
        finally
        {
            context.Response.Body = originalBody;
        }
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static string StatusCodeCode(int status) => status switch
    {
        StatusCodes.Status400BadRequest => "bad_request",
        StatusCodes.Status401Unauthorized => "unauthorized",
        StatusCodes.Status403Forbidden => "forbidden",
        StatusCodes.Status404NotFound => "not_found",
        StatusCodes.Status409Conflict => "conflict",
        StatusCodes.Status422UnprocessableEntity => "unprocessable_entity",
        StatusCodes.Status429TooManyRequests => "rate_limited",
        >= 500 => "internal_error",
        _ => "http_error"
    };

    private static string StatusTitle(int status) => status switch
    {
        StatusCodes.Status400BadRequest => "درخواست نامعتبر است",
        StatusCodes.Status401Unauthorized => "احراز هویت لازم است",
        StatusCodes.Status403Forbidden => "دسترسی مجاز نیست",
        StatusCodes.Status404NotFound => "منبع پیدا نشد",
        StatusCodes.Status409Conflict => "تعارض در وضعیت منبع",
        StatusCodes.Status422UnprocessableEntity => "داده قابل پردازش نیست",
        StatusCodes.Status429TooManyRequests => "تعداد درخواست‌ها بیش از حد مجاز است",
        >= 500 => "خطای داخلی سرور",
        _ => "درخواست ناموفق بود"
    };
}
