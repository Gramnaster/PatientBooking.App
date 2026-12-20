using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Auth.Register;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Auth;

internal sealed class RegisterEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Auth/register", HandleAsync)
            .WithName("Register")
            .WithSummary("Registers a patient account and queues its confirmation email.")
            .WithDescription(
                "Creates a new Patient account and queues an email confirmation message. Passwords must be at least 8 characters with uppercase, lowercase, digit, and symbol characters and must not be breached. Returns 400 on validation, duplicate email/username, or identity policy rejection (auth.identity-rejected), and 409 on a concurrent registration database conflict (auth.registration-conflict)."
            )
            .WithTags("Auth")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .AllowAnonymous();
    }

    private static async Task<Results<Ok<RegisteredUserDto>, ProblemHttpResult>> HandleAsync(
        [FromBody][Description("Patient registration details including email and compliant password.")] RegisterUserDto registerUserDto,
        RegisterHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(registerUserDto, ct));
}
