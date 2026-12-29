using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Xunit;

namespace PatientBooking.ConformanceTests;

[Collection(ConformanceCollection.Name)]
public sealed class AuthorizationMatrixConformanceTests(ConformanceFixture fixture)
{
    private const string ProblemContentType = "application/problem+json";
    private const string ClinicPlaceholder = "{clinicId}";
    private const string MissingId = "999999999";

    private static readonly string[] HttpMethods = ["get", "post", "put", "patch", "delete"];

    public static TheoryData<string, string> Operations()
    {
        TheoryData<string, string> data = [];
        foreach (OperationRule rule in AuthorizationMatrix.Rules)
        {
            data.Add(rule.Method, rule.Path);
        }

        return data;
    }

    [Fact]
    public async Task Matrix_RunningApi_ClassifiesExactlyItsOperations()
    {
        using HttpClient client = fixture.CreateClient();

        string json = await client.GetStringAsync(
            new Uri("/openapi/v1.json", UriKind.Relative),
            TestContext.Current.CancellationToken
        );

        using JsonDocument document = JsonDocument.Parse(json);
        string[] served =
        [
            .. document
                .RootElement
                .GetProperty("paths")
                .EnumerateObject()
                .SelectMany(
                    path => path
                        .Value
                        .EnumerateObject()
                        .Where(member => HttpMethods.Contains(member.Name, StringComparer.Ordinal))
                        .Select(member => $"{member.Name.ToUpperInvariant()} {path.Name}")
                ),
        ];
        string[] classified = [.. AuthorizationMatrix.Rules.Select(rule => $"{rule.Method} {rule.Path}")];
        string[] missing = [.. served.Except(classified, StringComparer.Ordinal)];
        string[] extra = [.. classified.Except(served, StringComparer.Ordinal)];
        string[] repeated =
        [
            .. classified.GroupBy(name => name, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key),
        ];
        Assert.True(
            missing.Length + extra.Length + repeated.Length == 0,
            $"""
            AuthorizationMatrix does not match the running API.
            Served but not classified: {string.Join(", ", missing)}
            Classified but not served: {string.Join(", ", extra)}
            Classified twice: {string.Join(", ", repeated)}
            """
        );
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task Operation_EveryCaller_IsAllowedOrDeniedByItsAccessClass(string method, string path)
    {
        OperationRule rule = AuthorizationMatrix.Rules.Single(
            r => string.Equals(r.Method, method, StringComparison.Ordinal) && string.Equals(
                r.Path,
                path,
                StringComparison.Ordinal
            )
        );
        List<string> failures = [];

        foreach (Caller caller in CallersOf(rule))
        {
            using HttpResponseMessage response = await SendAsync(rule, caller);
            string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            failures.AddRange(Check(rule, caller, response, body).Select(problem => $"{caller}: {problem}"));
        }

        Assert.True(
            failures.Count == 0,
            $"{method} {path} ({rule.Access}){Environment.NewLine}{string.Join(Environment.NewLine, failures)}"
        );
    }

    // Makes every permitted signed-in call itself, so it holds whatever order the tests run in.
    [Fact]
    public async Task Actors_AfterEveryPermittedCall_AreStillSignedIn()
    {
        foreach (OperationRule rule in AuthorizationMatrix.Rules)
        {
            foreach (Caller caller in CallersOf(rule).Where(c => c != Caller.Anonymous && rule.Permits(c)))
            {
                using HttpResponseMessage response = await SendAsync(rule, caller);
            }
        }

        // An access token outlives its session, so only the live refresh sessions show that one was lost.
        ConformanceActors actors = fixture.Actors;
        (string Name, string Token)[] probes =
        [
            ("admin", actors.AdminToken),
            ("patient", actors.PatientToken),
            ("other patient", actors.OtherPatientToken),
            ("employee", actors.EmployeeToken),
        ];
        List<string> failures = [];
        foreach ((string name, string token) in probes)
        {
            using HttpClient client = fixture.CreateClient(token);
            using HttpResponseMessage response = await client.GetAsync(
                new Uri("/api/Auth/sessions", UriKind.Relative),
                TestContext.Current.CancellationToken
            );
            string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                failures.Add($"{name}: listing sessions returned {Reply.Describe(response.StatusCode, body)}");
                continue;
            }

            using JsonDocument sessions = JsonDocument.Parse(body);
            if (sessions.RootElement.GetArrayLength() == 0)
            {
                failures.Add($"{name}: no live session is left");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task ClinicStaffRoutes_EmployeeOfAnotherClinic_AreAllForbidden()
    {
        OperationRule[] rules = [.. AuthorizationMatrix.Rules.Where(rule => rule.Access == AccessClass.ClinicStaff)];
        List<string> reached = [];

        foreach (OperationRule rule in rules)
        {
            using HttpResponseMessage response = await SendAsync(rule, Caller.OtherClinicEmployee);
            if (response.StatusCode != HttpStatusCode.Forbidden)
            {
                reached.Add($"{rule.Method} {rule.Path} returned {(int)response.StatusCode}");
            }
        }

        Assert.NotEmpty(rules);
        Assert.True(reached.Count == 0, $"An employee reached another clinic's routes: {string.Join("; ", reached)}");
    }

    [Fact]
    public async Task BookingAndWaitlistEntry_AnotherPatient_AreNotFoundAndUnchanged()
    {
        using HttpClient owner = fixture.CreateClient(fixture.Actors.PatientToken);
        using HttpClient other = fixture.CreateClient(fixture.Actors.OtherPatientToken);
        DateOnly day = TestBookings.BookableDay();
        int bookingId = await TestBookings.CreateAsync(owner, fixture.Actors.ClinicId, new TimeOnly(10, 0));
        int? entryId = null;
        try
        {
            entryId = await JoinWaitlistAsync(owner, day);
            string bookingBefore = await GetBodyAsync(owner, $"/api/Booking/{bookingId}");
            string waitlistBefore = await GetBodyAsync(owner, "/api/waitlist/mine");

            (string Method, string Path, string Code)[] attempts =
            [
                ("GET", $"/api/Booking/{bookingId}", "bookings.not-found"),
                ("DELETE", $"/api/Booking/{bookingId}", "bookings.not-found"),
                ("POST", $"/api/waitlist/{entryId}/accept", "waitlist.not-found"),
                ("DELETE", $"/api/waitlist/{entryId}", "waitlist.not-found"),
            ];
            List<string> failures = [];
            foreach ((string method, string path, string code) in attempts)
            {
                using HttpRequestMessage request = new(HttpMethod.Parse(method), new Uri(path, UriKind.Relative));
                using HttpResponseMessage response = await other.SendAsync(
                    request,
                    TestContext.Current.CancellationToken
                );
                string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                if (
                    response.StatusCode != HttpStatusCode.NotFound ||
                    !string.Equals(CodeOf(body), code, StringComparison.Ordinal)
                )
                {
                    failures.Add($"{method} {path} returned {Reply.Describe(response.StatusCode, body)}");
                }
            }

            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
            Assert.Equal(bookingBefore, await GetBodyAsync(owner, $"/api/Booking/{bookingId}"));
            Assert.Equal(waitlistBefore, await GetBodyAsync(owner, "/api/waitlist/mine"));
        }
        finally
        {
            // The entry goes first, so cancelling the booking has nobody to offer the slot to.
            if (entryId is { } id)
            {
                await DeleteAsync(owner, $"/api/waitlist/{id}");
            }

            await DeleteAsync(owner, $"/api/Booking/{bookingId}");
        }
    }

    // Only a route that names a clinic tells the two employee callers apart.
    private static IEnumerable<Caller> CallersOf(OperationRule rule) =>
        Enum.GetValues<Caller>().Where(
            caller => caller != Caller.OtherClinicEmployee || rule.Path.Contains(
                ClinicPlaceholder,
                StringComparison.Ordinal
            )
        );

    private static IEnumerable<string> Check(
        OperationRule rule,
        Caller caller,
        HttpResponseMessage response,
        string body
    )
    {
        int status = (int)response.StatusCode;
        string got = Reply.Describe(response.StatusCode, body);
        bool challenged = response
            .Headers
            .WwwAuthenticate
            .Any(header => string.Equals(header.Scheme, "Bearer", StringComparison.Ordinal));
        if (rule.Permits(caller))
        {
            // A handler may answer 401 itself, so only the challenge shows that authentication refused the caller.
            if (response.StatusCode != rule.Allowed || challenged)
            {
                yield return $"expected to be let through with {(int)rule.Allowed}, got {got}";
            }
        }
        else if (caller == Caller.Anonymous)
        {
            if (response.StatusCode != HttpStatusCode.Unauthorized || !challenged)
            {
                yield return $"expected 401 with a Bearer challenge (challenge: {challenged}), got {got}";
            }
        }
        else if (response.StatusCode != HttpStatusCode.Forbidden || CodeOf(body) is not null)
        {
            // A handler's own 403 carries a code, so it would mean the caller got past authorization.
            yield return $"expected 403 from authorization, got {got}";
        }

        string? contentType = response.Content.Headers.ContentType?.MediaType;
        if (status >= 400 && !string.Equals(contentType, ProblemContentType, StringComparison.Ordinal))
        {
            yield return $"{status} has content type '{contentType}' instead of {ProblemContentType}";
        }

        foreach (
            string marker in ProblemAssert.LeakMarkers.Where(marker => body.Contains(marker, StringComparison.Ordinal))
        )
        {
            yield return $"{status} body contains '{marker}'";
        }
    }

    private static string? CodeOf(string body)
    {
        if (body is not ['{', ..])
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("code", out JsonElement code) ? code.GetString() : null;
    }

    private static async Task<string> GetBodyAsync(HttpClient client, string path)
    {
        using HttpResponseMessage response = await client.GetAsync(
            new Uri(path, UriKind.Relative),
            TestContext.Current.CancellationToken
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    }

    private static async Task DeleteAsync(HttpClient client, string path)
    {
        using HttpResponseMessage response = await client.DeleteAsync(
            new Uri(path, UriKind.Relative),
            TestContext.Current.CancellationToken
        );
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<int> ReadIdAsync(HttpResponseMessage response)
    {
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"Setup failed with {Reply.Describe(response.StatusCode, body)}");
        using JsonDocument document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("id").GetInt32();
    }

    private async Task<int> JoinWaitlistAsync(HttpClient owner, DateOnly day)
    {
        using HttpResponseMessage response = await owner.PostAsJsonAsync(
            new Uri($"/api/clinic/{fixture.Actors.ClinicId}/waitlist", UriKind.Relative),
            new { preferredDateUtc = day },
            TestContext.Current.CancellationToken
        );
        return await ReadIdAsync(response);
    }

    // A fresh client per request, so no call shares a rate-limit window with another.
    private async Task<HttpResponseMessage> SendAsync(OperationRule rule, Caller caller)
    {
        ConformanceActors actors = fixture.Actors;
        string? token = caller switch
        {
            Caller.Anonymous => null,
            Caller.Patient => actors.PatientToken,
            Caller.ClinicEmployee or Caller.OtherClinicEmployee => actors.EmployeeToken,
            Caller.Admin => actors.AdminToken,
            _ => throw new InvalidOperationException($"Unknown caller {caller}."),
        };
        int clinicId = caller == Caller.OtherClinicEmployee ? actors.OtherClinicId : actors.ClinicId;

        // Every id other than the clinic's names something that does not exist.
        string path = rule
            .Path
            .Replace(ClinicPlaceholder, $"{clinicId}", StringComparison.Ordinal)
            .Replace("{userId}", Guid.Empty.ToString(), StringComparison.Ordinal)
            .Replace("{credentialId}", "AAAA", StringComparison.Ordinal)
            .Replace("{id}", MissingId, StringComparison.Ordinal)
            .Replace("{bookingId}", MissingId, StringComparison.Ordinal)
            .Replace("{entryId}", MissingId, StringComparison.Ordinal)
            .Replace("{sessionId}", MissingId, StringComparison.Ordinal);

        using HttpClient client = fixture.CreateClient(token);
        using HttpRequestMessage request = new(
            HttpMethod.Parse(rule.Method),
            new Uri(path + rule.Query, UriKind.Relative)
        );
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        if (rule.Body is not null)
        {
            request.Content = new StringContent(rule.Body, Encoding.UTF8, new MediaTypeHeaderValue("application/json"));
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
