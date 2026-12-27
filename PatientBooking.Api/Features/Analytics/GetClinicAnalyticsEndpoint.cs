using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Analytics.GetClinicAnalytics;
using PatientBooking.Api.Authorization;
using PatientBooking.Api.Endpoints;
using PatientBooking.Api.Errors;

namespace PatientBooking.Api.Features.Analytics;

// Admins reach every clinic, employees only their own (AdminOrEmployee policy).
internal sealed class GetClinicAnalyticsEndpoint : IEndpoint
{
    private const int MaxRangeDays = 366;

    public void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints
            .MapGet("/api/clinic/{clinicId:int}/analytics", HandleAsync)
            .WithName("GetClinicAnalytics")
            .WithSummary("Returns a clinic's booking totals for a range of days.")
            .WithDescription(
                "Totals and daily figures for bookings created, checked in, completed, cancelled and missed, the average wait, and the revenue of completed bookings. Days are UTC and both ends of the range are included, up to 366 days. The figures come from booking events, so they normally trail the bookings by a few seconds, and by longer during an outage. Without event streaming they stop updating and keep the figures already recorded. Carries no patient details. Accessible to Admins for any clinic or Employees for their assigned clinic. Returns 400 for a missing, malformed, reversed or too long range (validation-failed), 401 when unauthenticated, 403 when lacking Admin or clinic Employee access, and 404 when the clinic is not found (clinics.not-found)."
            )
            .WithTags("ClinicAnalytics")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(AuthorizationPolicies.AdminOrEmployee)
            .AddEndpointFilter(ValidateRangeAsync);
    }

    private static async Task<Results<Ok<ClinicAnalyticsDto>, ProblemHttpResult>> HandleAsync(
        [Description("Identifier of the clinic.")] int clinicId,
        [FromQuery][Description("First UTC day of the range, as yyyy-MM-dd.")] DateOnly from,
        [FromQuery][Description("Last UTC day of the range, included, as yyyy-MM-dd.")] DateOnly to,
        GetClinicAnalyticsHandler handler,
        CancellationToken ct
    ) => OutcomeResults.ToOk(await handler.HandleAsync(clinicId, from, to, ct));

    // Runs after the group's binding filter, so both dates are present here.
    private static ValueTask<object?> ValidateRangeAsync(
        EndpointFilterInvocationContext invocation,
        EndpointFilterDelegate next
    )
    {
        DateOnly from = invocation.GetArgument<DateOnly>(1);
        DateOnly to = invocation.GetArgument<DateOnly>(2);
        string? error = (to.DayNumber - from.DayNumber) switch
        {
            < 0 => "The to date must not be before the from date.",
            >= MaxRangeDays => "The range must not be longer than 366 days.",
            _ => null,
        };

        return error is null
            ? next(invocation)
            : ValueTask.FromResult<object?>(Problems.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["to"] = [error]
            }));
    }
}
