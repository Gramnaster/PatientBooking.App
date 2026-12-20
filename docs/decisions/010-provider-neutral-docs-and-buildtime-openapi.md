# ADR-010: Provider-Neutral Docs Layout and Build-Time OpenAPI 3.2 Export

## Status

Accepted

## Context

1. Repository architectural decision records and engineering guides lived under `.claude/knowledge/`, coupling Antigravity, Codex, and Claude Code workflows to a Claude-specific folder path even though `AGENTS.md` is the shared canonical policy document.
2. OpenAPI 3.2 JSON was only served at runtime (`/openapi/v1.json` with Scalar UI at `/scalar/v1`). Neither CI nor agents had a committed, deterministic build-time OpenAPI contract to diff for unapproved breaking changes or inspect without booting the application or reading C# server source.
3. `Microsoft.AspNetCore.OpenApi` `11.0.1` ships runtime OpenAPI generation and XML-comment source generation, while Microsoft's official build-time document export integration uses `Microsoft.Extensions.ApiDescription.Server` (`11.0.1`, `PrivateAssets="all"`).

## Decision

1. **Provider-neutral documentation layout:** Move all ADRs to `docs/decisions/` and engineering knowledge guides to `docs/knowledge/`, removing `.claude/knowledge/`. All clients (`AGENTS.md`, skills, rules, agents, and source comments) reference `docs/decisions/` and `docs/knowledge/`.
2. **Build-time OpenAPI 3.2 export:** Add `Microsoft.Extensions.ApiDescription.Server` (`11.0.1`, `PrivateAssets="all"`) in `Directory.Packages.props` and `PatientBooking.Api.csproj` with `<OpenApiGenerateDocumentsOnBuild>true</OpenApiGenerateDocumentsOnBuild>` writing pure-LF `docs/openapi/v1.json`.
   - Guard build-time tooling (`Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider"`) in `Program.cs`, `ApiModule.cs`, and `InfrastructureModule.cs` so builds export `docs/openapi/v1.json` without database access, secrets, file logging, or hosted workers while preserving identical routes, schemas, and the `Bearer` security scheme.
   - Enable `<GenerateDocumentationFile>true</GenerateDocumentationFile>` (with `CS1591` suppressed) on `PatientBooking.Api.Application` and `PatientBooking.Api.Common` so XML comments on DTOs and enums feed `Microsoft.AspNetCore.OpenApi`'s XML comment generator automatically.
   - Add `OpenApiDocumentMetadataTransformer` to populate document info, describe framework schemas (`DayOfWeek`, `ProblemDetails`, `HttpValidationProblemDetails`), and normalize embedded CRLF to LF for cross-OS byte identity.
3. **Deterministic CI contract gate:** Add `scripts/check_openapi.py` (with `scripts/test_check_openapi.py` and `docs/openapi/approved-breaking-changes.json`) to enforce pure LF, OpenAPI 3.2 structure, committed-spec sync, complete endpoint/parameter/body/response/schema descriptions, and deterministic breaking-change diffing against the base git ref.

## Consequences

### Positive

- Antigravity, Claude Code, and Codex share one provider-neutral `docs/` tree with zero `.claude/knowledge/` coupling.
- `dotnet build` keeps `docs/openapi/v1.json` fresh with zero secrets and zero Docker/database dependency, including inside the `Dockerfile` multi-stage build.
- Agents can consume `docs/openapi/v1.json` directly as a complete, self-sufficient API contract without reading server source code.
- Missing endpoint/schema descriptions and unapproved breaking API diffs fail deterministically in local checks and CI.

### Negative

- Every new endpoint or DTO property requires XML comments or `.WithDescription(...)`/`[Description(...)]` to pass the OpenAPI check.
- `dotnet build` invokes `dotnet-getdocument.dll` after compiling `PatientBooking.Api`, adding a few seconds to API builds.

### Mitigations

- `scripts/check_openapi.py` pinpoints the exact missing description or unapproved breaking change ID.
- Intentional breaking changes can be explicitly recorded with rationale in `docs/openapi/approved-breaking-changes.json` after owner approval.
