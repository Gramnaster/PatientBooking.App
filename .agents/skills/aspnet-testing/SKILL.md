---
name: aspnet-testing
description: >
  Tests for this repo: xUnit v3 on Microsoft.Testing.Platform, run sequentially,
  shared collection fixtures over Testcontainers SQL Server, RabbitMQ, and
  smtp4dev, WebApplicationFactory<Program> endpoint tests with real JWT logins,
  and the email pipeline worker tests. Use when writing, fixing, running, or
  reviewing tests.
---

# Testing

`PatientBooking.Api.Tests` holds 24 tests (Phase 1 baseline) in 7 classes. They are integration
tests against real containers; there are no in-memory databases and no mocking framework.

## Running

```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
dotnet test PatientBooking.App.slnx --list-tests     # discovery only, no Docker needed
dotnet test PatientBooking.App.slnx                  # full run, Docker Desktop must be running
```

- `global.json` selects the Microsoft.Testing.Platform runner, so `dotnet test` drives the MTP
  test executable (`UseMicrosoftTestingPlatformRunner`). The built
  `PatientBooking.Api.Tests\bin\Debug\net11.0\PatientBooking.Api.Tests.exe` also runs directly.
- `xunit.runner.json` disables all parallelism. The fixtures share containers and some tests
  stop SQL Server or apply broker policies, so they must run one at a time.
- New `dotnet test` exit codes in .NET 11: 3 means a timeout, 13 means the max-failed limit hit.
- If Docker is stopped, report that the suite did not run; never count discovery as a pass.

## Fixtures (shared per collection)

| Collection | Fixture | Provides |
|---|---|---|
| `BookingEndpointCollection` | `BookingEndpointTestFixture` (`WebApplicationFactory<Program>`) | SQL Server 2022 container, migrated schema, `CreatePatientClientAsync(firstName, lastName, ct)` (registers a patient, logs in through the real endpoint, returns a Bearer `HttpClient` and user ID), `CreateRawDbContext` |
| `MessagingCollection` | `MessagingTestFixture` | SQL Server + RabbitMQ + smtp4dev, `CreateServiceProvider` for the worker graph, SQL stop/start, failed-queue helpers |
| `EmailCollection` | `EmailTestFixture` | smtp4dev and a real `SmtpIdentityEmailSender`, `GetLatestHtmlBodyAsync` |

Add tests to an existing collection before creating a new container fixture. Containers start
once per collection, which is what keeps the suite tolerable.

## Writing a test

```csharp
[Collection(BookingEndpointCollection.Name)]
public sealed class BookingCancellationEndpointTests(BookingEndpointTestFixture fixture)
{
    [Fact]
    public async Task CancelBookingAsync_AnotherPatientsBooking_ReturnsNotFoundAndLeavesBookingActive()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (HttpClient owner, _) = await fixture.CreatePatientClientAsync("Ben", "Santos", ct);
        (HttpClient other, _) = await fixture.CreatePatientClientAsync("Carla", "Cruz", ct);
        GetBookingDto created = await CreateBookingAsync(owner, DateTimeOffset.UtcNow.AddDays(31), ct);

        using HttpResponseMessage response =
            await other.DeleteAsync(new Uri($"/api/Booking/{created.Id}", UriKind.Relative), ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
```

- Name tests `MethodName_Scenario_ExpectedResult` (CA1707 is suppressed in this project for it).
- Arrange, act, assert separated by blank lines; one behavior per test.
- Use `TestContext.Current.CancellationToken` for every async call.
- Pass `Uri` objects to `HttpClient` (CA2234 is on under `AnalysisMode=All`).
- Assert with xUnit `Assert.*`. FluentAssertions 8 is commercially licensed; do not add it.
- Create unique users per test (`CreatePatientClientAsync`) instead of cleaning shared state;
  test-local helpers such as `CreateBookingAsync` stay private to the test class.
- Assert on observable outcomes: status codes, response bodies, database rows via
  `CreateRawDbContext`, and delivered mail in smtp4dev. Never assert which internal method ran.

## Coverage expectations for an endpoint

401 without a token, 404 for another patient's resource, the happy path, and invalid input
(400 with ProblemDetails). Endpoint changes in Phase 5 must keep every existing assertion
unchanged; the 24 baseline tests are the regression floor.

## Gaps

The worker tests do not cover HTTP routing; endpoint coverage comes only from
`WebApplicationFactory` tests. There is no `FakeTimeProvider` yet; time-sensitive tests pick
appointment times relative to `TimeProvider.System`.

Hand test strategy to the `test-engineer` subagent.
