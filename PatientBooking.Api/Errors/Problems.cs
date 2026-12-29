using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Errors;

// Every error response is RFC 9457 ProblemDetails with a stable code under "code". No discard arm: a new AppError case fails the build.
[SuppressMessage("Maintainability", "CA1515", Justification = "AppErrorMappingTests in the test assembly proves every AppError case maps.")]
public static class Problems
{
    public const string ValidationFailedCode = "validation-failed";

    private const string UnreadableJsonMessage =
        "The JSON is malformed, is missing a required property, or has a value of the wrong type.";

    public static ProblemHttpResult For(AppError error) =>
        TypedResults.Problem(
            detail: error.Detail,
            statusCode: StatusCodeFor(error),
            extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = error.Code }
        );

    public static int StatusCodeFor(AppError error) => error switch
    {
        BadRequestError => StatusCodes.Status400BadRequest,
        UnauthorizedError => StatusCodes.Status401Unauthorized,
        ForbiddenError => StatusCodes.Status403Forbidden,
        NotFoundError => StatusCodes.Status404NotFound,
        ConflictError => StatusCodes.Status409Conflict,
        ServiceUnavailableError => StatusCodes.Status503ServiceUnavailable,
    };

    public static ValidationProblem Validation(IDictionary<string, string[]> errors) =>
        TypedResults.ValidationProblem(
            errors,
            extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = ValidationFailedCode }
        );

    // CustomizeProblemDetails: the framework writes malformed-JSON 400s itself, so give them the same code,
    // on this API's IEndpoint routes only (the Identity API endpoints stay untouched).
    internal static void AddValidationCode(ProblemDetailsContext context)
    {
        Type? declaringType = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<MethodInfo>()?.DeclaringType;
        if (
            context.ProblemDetails is HttpValidationProblemDetails validation &&
            declaringType is not null && typeof(IEndpoint).IsAssignableFrom(
                declaringType
            ) && validation.Extensions.TryAdd("code", ValidationFailedCode)
        )
        {
            // No code yet means the framework wrote it, and its messages quote internal .NET type names.
            foreach (string key in validation.Errors.Keys.ToArray())
            {
                validation.Errors[key] = [UnreadableJsonMessage];
            }
        }
    }

    // UseStatusCodePages: give empty 401, 403, 404, 405, and 415 RFC 9457 bodies (routing's Allow header stays); other statuses pass through. TryWrite keeps the empty response when no writer accepts the Accept header.
    internal static Task WriteEmptyStatusProblemAsync(StatusCodeContext context)
    {
        HttpContext httpContext = context.HttpContext;
        int statusCode = httpContext.Response.StatusCode;
        if (
            statusCode is not (StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound or StatusCodes.Status405MethodNotAllowed or StatusCodes.Status415UnsupportedMediaType)
        )
        {
            return Task.CompletedTask;
        }

        return httpContext
            .RequestServices
            .GetRequiredService<IProblemDetailsService>()
            .TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                ProblemDetails = { Status = statusCode },
            })
            .AsTask();
    }
}
