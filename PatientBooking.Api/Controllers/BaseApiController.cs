using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Controllers;

public abstract class BaseApiController : ControllerBase
{
    // Success → 200 + body; failure → mapped ProblemDetails
    protected ActionResult<T> ToActionResult<T>(Outcome<T> outcome) => outcome switch
    {
        Success<T> success => Ok(success.Value),
        AppError error => ToProblem(error),
    };

    // Success → 204 (update/delete has no body); failure → mapped ProblemDetails
    protected ActionResult ToActionResult(Outcome outcome) => outcome switch
    {
        Success => NoContent(),
        AppError error => ToProblem(error),
    };

    // Every error response is RFC 9457 ProblemDetails, with the stable error code under "code".
    private ObjectResult ToProblem(AppError error)
    {
        ObjectResult problem = Problem(detail: error.Detail, statusCode: AppErrorStatusCodes.For(error));
        if (problem.Value is ProblemDetails details)
        {
            details.Extensions["code"] = error.Code;
        }

        return problem;
    }
}
