using System.Reflection;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http.Metadata;
using PatientBooking.Api.Errors;

namespace PatientBooking.Api.Filters;

// Root-group filter for every [FromBody] argument: DataAnnotations first and alone (MVC model state short-circuited
// before FluentValidation ran), then the registered IValidator<T>. Endpoints without a body get no filter.
internal static class RequestValidationFilterFactory
{
    public static EndpointFilterDelegate Create(EndpointFilterFactoryContext context, EndpointFilterDelegate next)
    {
        var services = context.ApplicationServices.GetRequiredService<IServiceProviderIsService>();

        BodyParameter[] bodies =
        [
            .. context
                .MethodInfo
                .GetParameters()
                .Where(parameter => parameter.GetCustomAttributes().OfType<IFromBodyMetadata>().Any())
                .Select(parameter =>
                {
                    Type validatorType = typeof(IValidator<>).MakeGenericType(parameter.ParameterType);
                    return new BodyParameter(
                        parameter.Position,
                        BodyAnnotationValidator.For(parameter.ParameterType),
                        services.IsService(validatorType) ? validatorType : null
                    );
                }),
        ];

        return bodies.Length == 0 ? next : invocation => ValidateAsync(invocation, next, bodies);
    }

    private static async ValueTask<object?> ValidateAsync(
        EndpointFilterInvocationContext invocation,
        EndpointFilterDelegate next,
        BodyParameter[] bodies
    )
    {
        ValidationErrors errors = new();
        foreach (BodyParameter body in bodies)
        {
            if (invocation.Arguments[body.Position] is { } model)
            {
                body.Annotations.Validate(model, errors);
            }
        }

        if (errors.Count > 0)
        {
            return Problems.Validation(errors.ToDictionary());
        }

        foreach (BodyParameter body in bodies.Where(body => body.ValidatorType is not null))
        {
            if (invocation.Arguments[body.Position] is not { } model)
            {
                continue;
            }

            // Validators are scoped, so resolve per request.
            var validator = (IValidator)invocation.HttpContext.RequestServices.GetRequiredService(body.ValidatorType!);
            ValidationResult result = await validator.ValidateAsync(
                new ValidationContext<object>(model),
                invocation.HttpContext.RequestAborted
            );

            foreach (ValidationFailure failure in result.Errors)
            {
                errors.Add(failure.PropertyName, failure.ErrorMessage);
            }
        }

        return errors.Count > 0 ? Problems.Validation(errors.ToDictionary()) : await next(invocation);
    }

    private sealed record BodyParameter(int Position, BodyAnnotationValidator Annotations, Type? ValidatorType);
}
