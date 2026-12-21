using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace PatientBooking.Api.Caching;

// Output caching serves 304 for If-None-Match only when the stored response carries an ETag, and it never creates one.
// This filter runs on the endpoint only when the output cache misses, then the ETag is stored with the response.
// The tag is a weak validator over a SHA-256 of the JSON body, because compressed and identity bytes differ.
[SuppressMessage("Performance", "CA1812", Justification = "Activated by the endpoint pipeline via AddEndpointFilter<StrongEtagEndpointFilter>.")]
internal sealed class StrongEtagEndpointFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        object? result = await next(context);

        HttpContext httpContext = context.HttpContext;

        // Authenticated responses are never output-cached, so they need no validator.
        if (httpContext.Request.Headers.ContainsKey(HeaderNames.Authorization))
        {
            return result;
        }

        // Results<Ok<T>, ProblemHttpResult> wraps the real result; only a 200 body gets a validator.
        if (
            result is INestedHttpResult
            {
                Result: IValueHttpResult { Value: { } value } and IStatusCodeHttpResult
                {
                    StatusCode: StatusCodes.Status200OK
                }
            }
        )
        {
            JsonSerializerOptions options = httpContext
                .RequestServices
                .GetRequiredService<IOptions<JsonOptions>>()
                .Value
                .SerializerOptions;
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), options);
            httpContext.Response.Headers.ETag = string.Create(
                CultureInfo.InvariantCulture,
                $"W/\"{Convert.ToHexString(SHA256.HashData(body))}\""
            );
        }

        return result;
    }
}
