using System.ComponentModel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Waitlist.LeaveWaitlist;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Waitlist;

internal sealed class LeaveWaitlistEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapDelete("/api/waitlist/{entryId:int}", HandleAsync)
            .WithName("LeaveWaitlist")
            .WithSummary("Leaves the waitlist, declining any open offer.")
            .WithDescription(
                "Cancels one of the authenticated Patient's own waitlist entries. A slot already offered to the caller goes to the next matching patient. Returns 400 for an invalid entry id, 401 when unauthenticated, 403 without a Patient profile (bookings.patient-profile-missing), 404 when the entry does not exist or belongs to another patient (waitlist.not-found), and 409 when the entry is already finished (waitlist.invalid-status-transition)."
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
    /// <summary>Leaves the waitlist, declining any open offer.</summary>
    internal static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        [Description("Waitlist entry identifier.")] int entryId,
        LeaveWaitlistHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToNoContent(await handler.HandleAsync(entryId, ct));
}
