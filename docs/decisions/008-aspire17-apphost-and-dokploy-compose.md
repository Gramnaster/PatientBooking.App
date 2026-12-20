# ADR-008: Aspire 17 AppHost and Dokploy Compose

## Status

Accepted (Phase 7 of the .NET 11 modernization, 2026-12-19). The AppHost is local orchestration only. Dokploy
keeps deploying the hand-written root `docker-compose.yml`; section 7 records why `Aspire.Hosting.Docker` was
probed and not adopted.

## Context

Phase 7 adds an Aspire AppHost for local orchestration (SQL Server, RabbitMQ, smtp4dev, the Api). The plan also
asked whether the same resource graph could generate the Dokploy Compose file. Aspire 17 changed how an AppHost is declared,
so each choice below records what was measured instead of assumed.

## Decision

### 1. Pins

`Aspire.Hosting.AppHost`, `Aspire.Hosting.Dotnet`, `Aspire.Hosting.RabbitMQ`, and `Aspire.Hosting.SqlServer`
are all 17.0.2, the latest stable on NuGet. `Aspire.Hosting.*` packages stay on one release. The AppHost
adds a direct `Microsoft.Bcl.Cryptography` reference (11.x pin) because the Aspire packages bring in
10.0.15, which fails restore with NU1903 under `TreatWarningsAsErrors` (`measured`).

### 2. Plain `Microsoft.NET.Sdk`, not `Aspire.AppHost.Sdk`

`Aspire.AppHost.Sdk/17.0.2` is obsolete in Aspire 17. It raised ASPIRE012, which this repo's warning bar turns
into a build error (`measured`). The AppHost therefore uses `Microsoft.NET.Sdk` plus explicit package
references, as the Aspire 17 migration guide (`aspire docs get migrate-to-the-new-dotnetprojectresource`)
describes. `Directory.Build.props` still supplies the TFM and analyzers. MA0048 is switched off for
`AppHost.cs` alone in `.editorconfig`, because the top-level statements compile to a class named `Program`.

### 3. `AddDotnetProject` instead of `AddProject<T>`

Both `api` and `migrator` use `builder.AddDotnetProject(name, path)` (`measured`):

- It compiled on the first try, with no `#pragma warning disable ASPIREDOTNETPROJECT001`. The brief expected
  that pragma; 17.0.2 does not report the diagnostic, and the migration guide says it is not needed.
- The migration guide marks `AddProject` and `AddCSharpApp` obsolete in 17 (CS0618), so `AddProject<T>` was
  not tried.
- A throwaway probe outside the repo built the same resource graph and read it back without starting
  anything. `migrator` carries `--migrate` and explicit start, both resources wait for `sqlserver` and
  `PatientBookingDb`, `api` has `ASPNETCORE_ENVIRONMENT=Development` and no wait on `rabbitmq`, and the
  RabbitMQ image tag is still `4.3.4-management-alpine` after `WithManagementPlugin()`, because
  `WithImageTag` runs after it. Volumes are named `sqlserver-data` and `rabbitmq-data`. Real startup,
  health, and port behavior belong to Task 4.
- The AppHost keeps a `ProjectReference` to the Api with `ReferenceOutputAssembly="false"`. `AddDotnetProject`
  takes a path, so the reference only builds the Api first and keeps the AppHost to Api edge in the project
  graph.

### 4. Secrets stay in the Api's own user-secrets

`JwtSettings__Key`, `LookupProtection__Key`, `Authentication__Google__ClientId`, `AdminSeed__*`, and
`App__PublicBaseUrl` are not set by the AppHost. The Api runs in Development locally and reads its
`dotnet user-secrets`, so the AppHost never holds those values. Only the SQL SA password and the RabbitMQ
password are AppHost parameters. They get a generated default (no special characters) persisted in the
AppHost's user-secrets, so a data volume keeps matching its password across restarts. The generator sets
`MinLower`, `MinUpper`, and `MinNumeric` to 1, so every password has all three character classes SQL Server's
complexity rule needs.

### 5. smtp4dev and the first local run

smtp4dev is a local-only sink; production SMTP stays in Dokploy's Environment tab. The AppHost sets `EmailSettings__Username` and `EmailSettings__Password`
to empty values on the Api, which overrides any real SMTP credentials in its user-secrets so the sender skips
SMTP AUTH (measured in Task 4: the empty values survive into the `api` environment).
Aspire creates `PatientBookingDb` empty and migrations stay manual, so start `migrator` once with
`aspire resource migrator start`, then restart `api` if it crashed on AdminSeed against unmigrated tables.
The admin seed is also skipped locally: Task 4 measured a crash because the Api's user-secrets held
`AdminSeed:Email` without `Password`, `FirstName`, and `LastName`, so run mode overrides `AdminSeed__Email`
and `AdminSeed__Password` with empty values (an empty email with an empty password skips; an empty email
with a password throws, so both must be overridden). Delete those two lines in `AppHost.cs` to seed an admin
locally, and set all four secrets.

The AppHost keeps `docker/dev.compose.yaml` as a fallback: `aspire start` is the primary local workflow, and the
compose file stays for `dotnet watch` runs and Seq, which the AppHost does not model.

### 6. ServiceDefaults and the Dockerfile

`PatientBooking.ServiceDefaults` adds service discovery but no default resilience handler, because the HIBP
client keeps its own tuned one. The Dockerfile gained one `COPY` line for the ServiceDefaults `.csproj`
because its restore layer lists every project the Api references. The AppHost is not copied.

### 7. `Aspire.Hosting.Docker` probed and not adopted (Task 5, measured)

Task 5 added `Aspire.Hosting.Docker` 17.0.2 (`AddDockerComposeEnvironment`, `ConfigureComposeFile`) and ran
`aspire publish` into a scratch folder (deleted afterwards). JP chose option C at Gate 2: remove the package and the
publish block, and keep the root `docker-compose.yml` as the only Dokploy source of truth. Findings behind it:

- **It works mechanically.** `AddDotnetProject` publishes, and a `ConfigureComposeFile` callback can reshape the
  output until `docker compose --profile tools config` matches the root file except for four empty
  `bind: {}`/`volume: {}` markers (`measured`).
- **The callback is a shadow spec.** Matching Dokploy needs a callback that clears each service's networks,
  `expose`, and `depends_on`, then rewrites the `api` and `migrator` environments as literal `${...}` strings, the
  healthchecks, the `dokploy-network` and `api-keys` entries, and the loopback RabbitMQ port. That second copy
  of the spec drifts from the root file without any check noticing, and Aspire writes none of the root file's
  rationale comments.
- **Aspire mutates what Dokploy owns.** Its raw output added a second forwarded-headers pass
  (`ASPNETCORE_FORWARDEDHEADERS_ENABLED`, which could change the IP the rate limiter partitions on), a reshaped
  connection string, seven `PATIENTBOOKINGDBCONNECTIONSTRING_*` variables (`_URI` embeds the password), `HTTP_PORTS`,
  an OTLP retry flag, an `aspire` bridge network, and `service_started` for every dependency.
- **Decision.** The AppHost has no publish mode and no `isRunMode` branches. Run `docker compose config --quiet`
  and `docker build -t patientbooking-api:verify .` against the root file as the deploy check.

## Consequences

### Positive

- No hand-typed secret is needed for `aspire start`, and the Api never needs a copy of its own secrets.
- The outbox invariant holds: the Api does not wait on RabbitMQ, so bookings save while the broker is down.

### Negative

- `AddDotnetProject` is new in 17, so there is little prior art, and the Aspire watch workflow does not
  support it yet.
- `aspire start` needs the Aspire CLI (`aspire` is not on PATH here). `dotnet build` of the AppHost does not (`measured`: restore, format check, and Release build of the whole `.slnx` passed 0/0 in a clean `mcr.microsoft.com/dotnet/sdk:11.0` Linux container with no Aspire CLI).

### Mitigations

- Task 4 smoke-tested the real run mode, and Task 8 re-ran it after the publish code was removed.
