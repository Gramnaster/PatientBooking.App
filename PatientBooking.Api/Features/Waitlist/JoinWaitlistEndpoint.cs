using System.ComponentModel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Waitlist.Common;
using PatientBooking.Api.Application.Features.Waitlist.JoinWaitlist;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Waitlist;

internal sealed class JoinWaitlistEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapPost("/api/clinic/{clinicId:int}/waitlist", HandleAsync)
            .WithName("JoinWaitlist")
            .WithSummary("Joins a clinic's waitlist for one date.")
            .WithDescription(
                "Adds the authenticated Patient to the clinic's waitlist for a UTC date. When a slot opens that day, the earliest matching patient receives a time-limited offer. Returns 400 on validation errors, 401 when unauthenticated, 403 without a Patient profile (bookings.patient-profile-missing), 404 when the clinic does not exist (clinics.not-found), and 409 when already waiting for that clinic and date (waitlist.already-joined)."
            )
            .WithTags("Waitlist")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Patient" });
    }

    // Internal, not private: the OpenAPI XML comment generator skips private members.
    /// <summary>Joins a clinic's waitlist for one date.</summary>
    /// <returns>The waitlist entry, including the <c>id</c> used to accept an offer or leave.</returns>
    internal static async Task<Results<Ok<WaitlistEntryDto>, ProblemHttpResult>> HandleAsync(
        [Description("Identifier of the clinic to wait for.")] int clinicId,
        [FromBody][Description("Preferred UTC date and appointment length.")] JoinWaitlistDto dto,
        JoinWaitlistHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(clinicId, dto, ct));
}
