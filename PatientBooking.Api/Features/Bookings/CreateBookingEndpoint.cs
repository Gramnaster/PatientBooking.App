using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Bookings.CreateBooking;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Bookings;

internal sealed class CreateBookingEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/Booking", HandleAsync)
            .WithName("CreateBooking")
            .WithSummary("Books an appointment for the caller.")
            .WithTags("Booking")
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Patient" });
    }

    // Internal, not private: the OpenAPI XML comment generator skips private members.
    /// <summary>Books an appointment for the caller.</summary>
    /// <returns>The created booking, including the <c>id</c> to use for cancellation.</returns>
    internal static async Task<Results<Ok<GetBookingDto>, ProblemHttpResult>> HandleAsync(
        [FromHeader(Name = "Idempotency-Key")] string idempotencyKey,
        [FromBody] CreateBookingDto dto,
        CreateBookingHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(dto, idempotencyKey, ct));
}
