using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Endpoints;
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
            {
                new ServiceUnavailableError("tests.service-unavailable", "Unavailable."),
                StatusCodes.Status503ServiceUnavailable
            },
        };

    [Fact]
    public void EveryErrorCase_CoversEveryAppErrorSubtype()
    {
        IEnumerable<Type> subtypes = typeof(AppError).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(AppError)));

        IEnumerable<Type> covered = EveryErrorCase.Select(row => row.Data.Item1.GetType());

        Assert.Equal(
            subtypes.Select(t => t.Name).Order(StringComparer.Ordinal),
            covered.Select(t => t.Name).Order(StringComparer.Ordinal)
        );
    }

    [Theory]
    [MemberData(nameof(EveryErrorCase))]
    public void ToOkAndToNoContent_ErrorOutcome_ReturnsProblemDetailsWithStatusDetailAndCode(AppError error, int status)
    {
        AssertProblem(OutcomeResults.ToNoContent(error).Result, error, status);
        AssertProblem(OutcomeResults.ToOk<string>(error).Result, error, status);
    }

    [Fact]
    public void ToOk_SuccessWithValue_ReturnsOkWithValue()
    {
        Results<Ok<string>, ProblemHttpResult> result = OutcomeResults.ToOk<string>(new Success<string>("booked"));

        Assert.Equal("booked", Assert.IsType<Ok<string>>(result.Result).Value);
    }

    [Fact]
    public void ToNoContent_SuccessWithoutValue_ReturnsNoContent()
    {
        Assert.IsType<NoContent>(OutcomeResults.ToNoContent(Success.Instance).Result);
    }

    private static void AssertProblem(IResult result, AppError error, int status)
    {
        ProblemHttpResult problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal((status, status), (problem.StatusCode, problem.ProblemDetails.Status));
        Assert.Equal(error.Detail, problem.ProblemDetails.Detail);
        Assert.Equal(error.Code, problem.ProblemDetails.Extensions["code"]);
    }
}
