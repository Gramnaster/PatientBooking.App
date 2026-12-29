using System.Net;
using System.Text.Json;
using Xunit;

namespace PatientBooking.ConformanceTests;

// The error contract every failed request must meet.
internal static class ProblemAssert
{
    // Traces, exception types, connection strings, and SQL.
    public static readonly IReadOnlyList<string> LeakMarkers =
    [
        "   at ",
        "Exception",
        "Npgsql",
        "System.",
        "Microsoft.",
        "PatientBooking.",
        "Host=",
        "Server=",
        "Username=",
        "Password=",
        "amqp://",
        "SELECT ",
        "INSERT INTO",
        "UPDATE \"",
        "DELETE FROM",
    ];

    // A null code means the API sets none for this error. Secrets are values the body must never echo.
    public static async Task MatchesAsync(
        HttpResponseMessage response,
        HttpStatusCode status,
        string? code,
        params string[] secrets
    )
    {
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        string? contentType = response.Content.Headers.ContentType?.MediaType;
        Assert.True(
            response.StatusCode == status && string.Equals(
                contentType,
                "application/problem+json",
                StringComparison.Ordinal
            ),
            $"Expected {(int)status} application/problem+json, got '{contentType}': {Reply.Describe(response.StatusCode, body)}"
        );

        using JsonDocument document = JsonDocument.Parse(body);
        Assert.Equal((int)status, document.RootElement.GetProperty("status").GetInt32());
        if (code is not null)
        {
            Assert.Equal(code, document.RootElement.GetProperty("code").GetString());
        }

        foreach (string marker in LeakMarkers)
        {
            Assert.DoesNotContain(marker, body, StringComparison.Ordinal);
        }

        foreach (string secret in secrets)
        {
            Assert.DoesNotContain(secret, body, StringComparison.OrdinalIgnoreCase);
        }
    }
}
