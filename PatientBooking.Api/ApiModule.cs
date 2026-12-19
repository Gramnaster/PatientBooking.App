using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using PatientBooking.Api.Authorization;
using PatientBooking.Api.Endpoints;
using PatientBooking.Api.Errors;
using PatientBooking.Api.Filters;
using PatientBooking.Api.OpenApi;

namespace PatientBooking.Api;

// The HTTP surface: JSON, binding, authorization policies, OpenAPI, and every IEndpoint under Features/.
internal static class ApiModule
{
    public static IServiceCollection AddApi(this IServiceCollection services)
    {
        services.ConfigureHttpJsonOptions(
            options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter())
        );

        // Development defaults to throwing on bad requests; BindingFailureFilterFactory shapes the 400 instead.
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);

        services.AddProblemDetails(options => options.CustomizeProblemDetails = Problems.AddValidationCode);

        services.AddAuthorizationBuilder().AddPolicy(
            AuthorizationPolicies.AdminOrEmployee,
            policy => policy.RequireAuthenticatedUser().AddRequirements(new AdminOrEmployeeRequirement())
        );
        services.AddScoped<IAuthorizationHandler, AdminOrEmployeeAuthorizationHandler>();

        // Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer<BearerSecuritySchemeTransformer>();
            options.AddOperationTransformer<BearerSecurityRequirementOperationTransformer>();
        });

        return services;
    }

    public static WebApplication MapApi(this WebApplication app)
    {
        // Binding failures are answered first; only fully bound requests reach body validation.
        app
            .MapGroup(string.Empty)
            .AddEndpointFilterFactory(BindingFailureFilterFactory.Create)
            .AddEndpointFilterFactory(RequestValidationFilterFactory.Create)
            .MapEndpoints();

        return app;
    }
}
