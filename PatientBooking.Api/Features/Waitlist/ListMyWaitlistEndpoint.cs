using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Waitlist.Common;
using PatientBooking.Api.Application.Features.Waitlist.ListMyWaitlist;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Waitlist;

internal sealed class ListMyWaitlistEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/waitlist/mine", HandleAsync)
            .WithName("ListMyWaitlist")
            .WithSummary("Lists the caller's own active waitlist entries.")
            .WithDescription(
                "Lists the authenticated Patient's waiting and offered entries for today and later dates, ordered by preferred date. Returns 401 when unauthenticated and 403 without a Patient profile (bookings.patient-profile-missing)."
            )
            .WithTags("Waitlist")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireAuthorization(new AuthorizeAttribute { Roles = "Patient" });
    }

    // Internal, not private: the OpenAPI XML comment generator skips private members.
    /// <summary>Lists the caller's own active waitlist entries.</summary>
    internal static async Task<Results<Ok<IReadOnlyList<WaitlistEntryDto>>, ProblemHttpResult>> HandleAsync(
        ListMyWaitlistHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(ct));
}
