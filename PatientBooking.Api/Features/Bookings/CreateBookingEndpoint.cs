using System.ComponentModel;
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
            .WithDescription(
                "Creates a booking for the authenticated Patient at an open clinic slot (:00, :15, :30 or :45 UTC in the future). Requires a unique Idempotency-Key header. Returns 400 on validation or past-slot errors, 401 when unauthenticated, 403 without a Patient profile, 404 when the clinic does not exist, and 409 when the clinic is closed (bookings.clinic-closed) or the slot is already booked (bookings.slot-unavailable)."
            )
            .WithTags("Booking")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Patient" });
    }

    // Internal, not private: the OpenAPI XML comment generator skips private members.
    /// <summary>Books an appointment for the caller.</summary>
    /// <returns>The created booking, including the <c>id</c> to use for cancellation.</returns>
    internal static async Task<Results<Ok<GetBookingDto>, ProblemHttpResult>> HandleAsync(
        [FromHeader(Name = "Idempotency-Key")][Description("Client-generated unique key preventing duplicate booking creation on retries.")] string idempotencyKey,
        [FromBody][Description("Target clinic identifier and future appointment start time aligned to :00, :15, :30 or :45 UTC.")] CreateBookingDto dto,
        CreateBookingHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(dto, idempotencyKey, ct));
}
