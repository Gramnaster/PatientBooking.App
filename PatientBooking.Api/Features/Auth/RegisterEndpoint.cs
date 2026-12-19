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
            .WithTags("Auth")
            .AllowAnonymous();
    }

    private static async Task<Results<Ok<RegisteredUserDto>, ProblemHttpResult>> HandleAsync(
        [FromBody] RegisterUserDto registerUserDto,
        RegisterHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(registerUserDto, ct));
}
