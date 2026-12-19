using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Controllers;

// Public so the test project can prove every AppError case has a status. No discard arm: a new case fails the build.
public static class AppErrorStatusCodes
{
    public static int For(AppError error) => error switch
    {
        BadRequestError => StatusCodes.Status400BadRequest,
        UnauthorizedError => StatusCodes.Status401Unauthorized,
        ForbiddenError => StatusCodes.Status403Forbidden,
        NotFoundError => StatusCodes.Status404NotFound,
        ConflictError => StatusCodes.Status409Conflict,
    };
}
