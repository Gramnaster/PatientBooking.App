using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Errors;

namespace PatientBooking.Api.Endpoints;

// Distinct names, not overloads: an AppError converts to both unions (CS0121). Non-async, so CA1508 reads the switches correctly.
[SuppressMessage("Maintainability", "CA1515", Justification = "AppErrorMappingTests in the test assembly proves both unions map.")]
public static class OutcomeResults
{
    // Success → 200 + body; failure → mapped ProblemDetails
    public static Results<Ok<T>, ProblemHttpResult> ToOk<T>(Outcome<T> outcome) => outcome switch
    {
        Success<T> success => TypedResults.Ok(success.Value),
        AppError error => Problems.For(error),
    };

    // Success → 204 (update/delete has no body); failure → mapped ProblemDetails
    public static Results<NoContent, ProblemHttpResult> ToNoContent(Outcome outcome) => outcome switch
    {
        Success => TypedResults.NoContent(),
        AppError error => Problems.For(error),
    };
}
