---
paths:
  - "PatientBooking.Api.Tests/**"
description: >
  Test conventions: xUnit v3 on Microsoft.Testing.Platform, WebApplicationFactory
  hosting, Testcontainers PostgreSQL/RabbitMQ/smtp4dev, fixtures, naming, and structure.
---

# Testing

## Stack

- `xunit.v3` on Microsoft.Testing.Platform (`global.json` selects the runner for `dotnet test`). Assert with plain `Assert.*`; FluentAssertions 8+ is commercial and stays out.
- Pass `TestContext.Current.CancellationToken` to every async call.
- Async setup and teardown implement xUnit v3 `IAsyncLifetime` with `ValueTask InitializeAsync()` and `ValueTask DisposeAsync()`.
- Host the API with `WebApplicationFactory<Program>` the way `BookingEndpointTestFixture` does: override `ConfigureWebHost`, set the environment and settings, swap services in `ConfigureTestServices`.
- Database tests run real PostgreSQL 18 (`postgres:18.7-alpine`) through `Testcontainers.PostgreSql` with the `InitialPostgres` migration applied; `PostgresParityTests` pins the behaviors that differ from SQL Server (collation, `xmin` concurrency, `timestamptz` precision, error mapping). Messaging tests add `Testcontainers.RabbitMq` and smtp4dev. `UseInMemoryDatabase` and SQLite stand-ins hide constraints, filtered indexes, and query translation, so they never substitute.
- Share containers with `ICollectionFixture<T>` (`BookingEndpointCollection`, `MessagingCollection`, `EmailCollection`). Give each test its own data instead of restarting a container. Tests run sequentially (`xunit.runner.json`) because fixtures mutate shared infrastructure.
- `ArchitectureTests` (ArchUnitNET core package, static SQL scanner, DFS acyclic `.csproj` check) and `DomainPropertyTests` (CsCheck) need no Docker. Give an ArchUnitNET rule about an external type a positive control, because `Types()` lists only the loaded architecture's own assemblies and an external-type rule can pass vacuously.
- Never use `EF.Functions.ILike`, `LIKE`, or regex on a column with a nondeterministic collation (`Clinic.Name`): PostgreSQL rejects them. Test names with equality or ordering only.
- Without Docker, run `dotnet test PatientBooking.App.slnx --list-tests` and report that the suite did not execute.

## Shape

- Name tests `MethodName_Scenario_ExpectedResult` (`CancelBookingAsync_InsideCutoffWindow_ReturnsConflict`). The test project suppresses CA1707 for these underscores.
- Arrange, Act, Assert, separated by blank lines. One behavior per test. Several asserts on one result are fine.
- Assert observable behavior: status code, body, stored rows, delivered mail, queue state.
- Use the real implementation of any type this repository owns. No mocking framework. Fakes stand in only at outside boundaries (Google token validation, the clock, SMTP).
- Each new route gets at least: no token gives 401, another patient's resource gives 404, valid input gives 200, 201, or 204, invalid input gives 400 with `ProblemDetails`.
- The 24 Phase 1 tests are the regression floor; never weaken an assertion to get a change through.
