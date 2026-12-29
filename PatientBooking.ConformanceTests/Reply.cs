using System.Globalization;
using System.Net;
using System.Text.Json;
using Xunit;

namespace PatientBooking.ConformanceTests;

// A response read to the end, so a burst of them holds no connections.
internal sealed record Reply(HttpStatusCode Status, string Body)
{
    private static readonly string[] ProblemFields = ["type", "title", "status", "code"];

    public int Id => Property("id").GetInt32();

    public JsonElement Property(string name)
    {
        using JsonDocument document = JsonDocument.Parse(Body);
        return document.RootElement.GetProperty(name).Clone();
    }

    public Reply Expect(HttpStatusCode status)
    {
        Assert.True(Status == status, $"Expected {(int)status}, got {this}");
        return this;
    }

    // Null accepts any problem code. A 5xx or a bare 409 never passes.
    public Reply ExpectConflict(string? code = null)
    {
        Expect(HttpStatusCode.Conflict);
        string? actual = Property("code").GetString();
        Assert.True(code is null || string.Equals(actual, code, StringComparison.Ordinal), $"Expected {code}: {this}");
        return this;
    }

    public override string ToString() => Describe(Status, Body);

    // For failure messages: only a problem's public fields, so no token or successful body reaches a log.
    public static string Describe(HttpStatusCode status, string body)
    {
        string summary = string.Create(CultureInfo.InvariantCulture, $"{(int)status}");
        if ((int)status < 400 || body is not ['{', ..])
        {
            return summary;
        }

        using JsonDocument document = JsonDocument.Parse(body);
        IEnumerable<string> fields = ProblemFields
            .Where(name => document.RootElement.TryGetProperty(name, out _))
            .Select(name => $"{name}={document.RootElement.GetProperty(name)}");
        return $"{summary} {string.Join(", ", fields)}";
    }
}
