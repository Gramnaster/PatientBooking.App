using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Controllers;
using Xunit;

namespace PatientBooking.Api.Tests.Domain;

public sealed class AppErrorMappingTests
{
    public static TheoryData<AppError, int> EveryErrorCase =>
        new()
        {
            { new BadRequestError("tests.bad-request", "Bad request."), StatusCodes.Status400BadRequest },
            { new UnauthorizedError("tests.unauthorized", "Unauthorized."), StatusCodes.Status401Unauthorized },
            { new ForbiddenError("tests.forbidden", "Forbidden."), StatusCodes.Status403Forbidden },
            { new NotFoundError("tests.not-found", "Not found."), StatusCodes.Status404NotFound },
            { new ConflictError("tests.conflict", "Conflict."), StatusCodes.Status409Conflict },
        };

    [Fact]
    public void EveryErrorCase_CoversEveryAppErrorSubtype()
    {
        IEnumerable<Type> subtypes = typeof(AppError)
            .Assembly
            .GetTypes()
            .Where(t => t.IsSubclassOf(typeof(AppError)));

        IEnumerable<Type> covered = EveryErrorCase.Select(row => row.Data.Item1.GetType());

        Assert.Equal(
            subtypes.Select(t => t.Name).Order(StringComparer.Ordinal),
            covered.Select(t => t.Name).Order(StringComparer.Ordinal)
        );
    }

    [Theory]
    [MemberData(nameof(EveryErrorCase))]
    public void ToActionResult_ErrorOutcome_ReturnsProblemDetailsWithStatusDetailAndCode(AppError error, int status)
    {
        OutcomeProbe probe = new();

        AssertProblem(probe.MapNoValue(error), error, status);
        AssertProblem(probe.MapValue(error).Result, error, status);
    }

    [Fact]
    public void ToActionResult_SuccessWithValue_ReturnsOkWithValue()
    {
        OutcomeProbe probe = new();

        ActionResult<string> result = probe.MapValue(new Success<string>("booked"));

        Assert.Equal("booked", Assert.IsType<OkObjectResult>(result.Result).Value);
    }

    [Fact]
    public void ToActionResult_SuccessWithoutValue_ReturnsNoContent()
    {
        OutcomeProbe probe = new();

        Assert.IsType<NoContentResult>(probe.MapNoValue(Success.Instance));
    }

    private static void AssertProblem(IActionResult? actionResult, AppError error, int status)
    {
        ObjectResult result = Assert.IsType<ObjectResult>(actionResult);
        ProblemDetails details = Assert.IsType<ProblemDetails>(result.Value);
        Assert.Equal((status, status), (result.StatusCode, details.Status));
        Assert.Equal(error.Detail, details.Detail);
        Assert.Equal(error.Code, details.Extensions["code"]);
    }

    // Not public, so MVC never discovers it as a controller.
    private sealed class OutcomeProbe : BaseApiController
    {
        public ActionResult MapNoValue(Outcome outcome) => ToActionResult(outcome);

        public ActionResult<string> MapValue(Outcome<string> outcome) => ToActionResult(outcome);
    }
}
