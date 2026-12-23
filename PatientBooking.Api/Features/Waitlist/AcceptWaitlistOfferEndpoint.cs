using System.ComponentModel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Waitlist.AcceptWaitlistOffer;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Waitlist;

internal sealed class AcceptWaitlistOfferEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/waitlist/{entryId:int}/accept", HandleAsync)
            .WithName("AcceptWaitlistOffer")
            .WithSummary("Accepts an offered slot and books it.")
            .WithDescription(
                "Books the slot offered to the authenticated Patient. An offer does not hold the slot, so another booking can take it first. The patient then returns to the waitlist with the same place in line. Repeating the call returns the same booking. Returns 400 for an invalid entry id, 401 when unauthenticated, 403 without a Patient profile (bookings.patient-profile-missing), 404 when the entry does not exist or belongs to another patient (waitlist.not-found), and 409 when the offer has expired (waitlist.offer-expired), no offer is open (waitlist.invalid-status-transition), the slot is taken (bookings.slot-unavailable), or the clinic is now closed at that time (bookings.clinic-closed)."
            )
            .WithTags("Waitlist")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Patient" });
    }

    // Internal, not private: the OpenAPI XML comment generator skips private members.
    /// <summary>Accepts an offered slot and books it.</summary>
    /// <returns>The booking created from the offer.</returns>
    internal static async Task<Results<Ok<GetBookingDto>, ProblemHttpResult>> HandleAsync(
        [Description("Waitlist entry identifier.")] int entryId,
        AcceptWaitlistOfferHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(entryId, ct));
}
