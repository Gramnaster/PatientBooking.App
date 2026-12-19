using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace PatientBooking.Api.Tests.Infrastructure;

// RFC 9457 checks shared by the endpoint tests: status, media type, and the stable extensions.code.
internal static class ProblemDetailsAssertions
{
    public static async Task<JsonElement> ReadProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        CancellationToken ct
    )
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal((int)expectedStatus, problem.GetProperty("status").GetInt32());
        return problem;
    }

    public static async Task AssertProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedCode,
        CancellationToken ct
    )
    {
        JsonElement problem = await ReadProblemAsync(response, expectedStatus, ct);
        Assert.Equal(expectedCode, problem.GetProperty("code").GetString());
    }
}
