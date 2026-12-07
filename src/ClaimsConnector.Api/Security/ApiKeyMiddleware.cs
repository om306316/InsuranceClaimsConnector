using System.Security.Cryptography;
using System.Text;

namespace ClaimsConnector.Api.Security;

public sealed class ApiKeyMiddleware(RequestDelegate next, IConfiguration configuration)
{
    public const string HeaderName = "X-API-Key";

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        if (!context.Request.Headers.TryGetValue(HeaderName, out var providedValues) ||
            string.IsNullOrEmpty(providedValues.FirstOrDefault()))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "Missing X-API-Key header." });
            return;
        }

        var expectedApiKey = configuration["CLAIMS_API_KEY"] ?? "dev-local-connector-key";
        var providedBytes = Encoding.UTF8.GetBytes(providedValues.First()!);
        var expectedBytes = Encoding.UTF8.GetBytes(expectedApiKey);
        var isValid = providedBytes.Length == expectedBytes.Length &&
                      CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);

        if (!isValid)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "Invalid API key." });
            return;
        }

        await next(context);
    }
}
