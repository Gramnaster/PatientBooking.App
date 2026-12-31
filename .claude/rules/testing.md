---
paths:
  - "PatientBooking.Api.Tests/**"
description: >
  Test stack, fixtures and shape.
---

# Testing

- xUnit v3 on Microsoft.Testing.Platform, plain `Assert.*`,
  `TestContext.Current.CancellationToken`. No mocking framework; fake only outside boundaries.
- Database tests use Testcontainers PostgreSQL with real migrations, never InMemory or SQLite.
- Share containers with `ICollectionFixture<T>`; each test owns its data. Tests run sequentially.
- `ArchitectureTests`, `RepoGuardrailTests` and `DomainPropertyTests` need no Docker.
- An ArchUnitNET rule about an external type needs a positive control, or it can pass vacuously.
- Name tests `MethodName_Scenario_ExpectedResult`; assert observable behavior.
- Each new route covers 401, another patient's 404, success, and invalid input as
  ProblemDetails 400.
- Never weaken an assertion to get a change through.
- Without Docker, run `dotnet test PatientBooking.App.slnx --list-tests` and say the suite did
  not run.
