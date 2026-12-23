using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Application.Features.Waitlist.ListClinicWaitlist;
using PatientBooking.Api.Authorization;
using PatientBooking.Api.Endpoints;

namespace PatientBooking.Api.Features.Waitlist;

internal sealed class ListClinicWaitlistEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/clinic/{clinicId:int}/waitlist", HandleAsync)
            .WithName("ListClinicWaitlist")
            .WithSummary("Lists a clinic's active waitlist, earliest first.")
            .WithDescription(
                "Lists the waiting and offered entries for today and later dates. Accessible to Admins for any clinic or Employees for their assigned clinic. Returns 400 for an invalid clinic id, 401 when unauthenticated, and 403 when lacking Admin or clinic Employee access."
            )
            .WithTags("Waitlist")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireAuthorization(AuthorizationPolicies.AdminOrEmployee);
    }

    // Internal, not private: the OpenAPI XML comment generator skips private members.
    /// <summary>Lists a clinic's active waitlist, earliest first.</summary>
    internal static async Task<Results<Ok<IReadOnlyList<ClinicWaitlistEntryDto>>, ProblemHttpResult>> HandleAsync(
        [Description("Identifier of the clinic whose waitlist to list.")] int clinicId,
        ListClinicWaitlistHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(clinicId, ct));
}
