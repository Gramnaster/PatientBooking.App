using System.Globalization;
using System.Reflection;
using Microsoft.AspNetCore.Http.Metadata;
using PatientBooking.Api.Errors;

namespace PatientBooking.Api.Filters;

// A missing required value (body, header, or query) still runs the endpoint filters, with a 400 already set
// (ThrowOnBadRequest = false). Answer it the way MVC model state did. Malformed JSON never gets here: the
// framework writes that 400 itself, before any filter runs.
internal static class BindingFailureFilterFactory
{
    public static EndpointFilterDelegate Create(EndpointFilterFactoryContext context, EndpointFilterDelegate next)
    {
        NullabilityInfoContext nullability = new();
        RequiredParameter[] required =
        [
            .. context
                .MethodInfo
                .GetParameters()
                .Select(parameter => (Parameter: parameter, Source: RequestSource(parameter)))
                .Where(item => item.Source is not null && IsNonNullable(item.Parameter, nullability))
                .Select(
                    item => new RequiredParameter(
                        item.Parameter.Position,
                        item.Source!.Value.Key,
                        item.Parameter.Name!,
                        item.Source.Value.IsBody,
                        // A value type that failed to bind arrives as its default, never as null.
                        item.Parameter.ParameterType.IsValueType
                            ? Activator.CreateInstance(item.Parameter.ParameterType)
                            : null
                    )
                ),
        ];

        return invocation => invocation.HttpContext.Response.StatusCode == StatusCodes.Status400BadRequest
            ? ValueTask.FromResult<object?>(BindingProblem(invocation, required))
            : next(invocation);
    }

    private static IResult BindingProblem(EndpointFilterInvocationContext invocation, RequiredParameter[] required)
    {
        RequiredParameter[] missing =
        [
            .. required.Where(
                parameter => invocation.Arguments[parameter.Position] is not { } value || value.Equals(
                    parameter.UnboundValue
                )
            )
        ];
        bool bodyMissing = missing.Any(parameter => parameter.IsBody);

        // No body and no Content-Type: MVC answered 415, not a missing-body 400.
        if (bodyMissing && string.IsNullOrEmpty(invocation.HttpContext.Request.ContentType))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType);
        }

        ValidationErrors errors = new();
        if (bodyMissing)
        {
            errors.Add(string.Empty, "A non-empty request body is required.");
        }

        foreach (RequiredParameter parameter in missing)
        {
            errors.Add(
                parameter.Key,
                string.Format(CultureInfo.InvariantCulture, "The {0} field is required.", parameter.Name)
            );
        }

        return Problems.Validation(errors.ToDictionary());
    }

    // Body, header, and query values come from the request. Route values are constrained by the template; services are DI.
    private static (string Key, bool IsBody)? RequestSource(ParameterInfo parameter)
    {
        object[] attributes = parameter.GetCustomAttributes(inherit: true);
        if (attributes.OfType<IFromBodyMetadata>().Any())
        {
            return (parameter.Name!, true);
        }

        if (attributes.OfType<IFromHeaderMetadata>().FirstOrDefault() is { } header)
        {
            return (header.Name ?? parameter.Name!, false);
        }

        return attributes.OfType<IFromQueryMetadata>().FirstOrDefault() is { } query
            ? (query.Name ?? parameter.Name!, false)
            : null;
    }

    private static bool IsNonNullable(ParameterInfo parameter, NullabilityInfoContext nullability) =>
        parameter.ParameterType.IsValueType
            ? Nullable.GetUnderlyingType(parameter.ParameterType) is null
            : nullability.Create(parameter).WriteState == NullabilityState.NotNull;

    private sealed record RequiredParameter(int Position, string Key, string Name, bool IsBody, object? UnboundValue);
}
