---
paths:
  - "**/*.csproj"
  - "Directory.Packages.props"
  - "Directory.Build.props"
  - ".config/dotnet-tools.json"
  - "global.json"
description: >
  NuGet rules: resolving versions, the .NET 11 line, central package management,
  commercial license traps, and the vulnerability scan.
---

# Packages

- Resolve versions from NuGet, never from memory. Run `dotnet add <project> package <Name>` without `--version`, or `dotnet package search <Name> --exact-match`, then confirm the version landed in `Directory.Packages.props` and the `.csproj` reference stays version-less (`ManagePackageVersionsCentrally`).
- `Microsoft.*`, `System.*`, and `Microsoft.EntityFrameworkCore.*` stay on the 11.x line to match `net11.0`. Stable releases only. Keep upgrades in their own change, and fix forward instead of downgrading.
- Pin a transitive dependency to the version its consumer declares unless a fix needs more: `Npgsql` stays at the version `Npgsql.EntityFrameworkCore.PostgreSQL` depends on (both 11.0.0, with `Npgsql.OpenTelemetry`), and `Microsoft.Bcl.Cryptography` is lifted to 11.x only to clear NU1903 (removing the pin brings NU1903 back). `CentralPackageTransitivePinningEnabled` is on, so a `PackageVersion` also pins transitive packages. `TngTech.ArchUnitNET` stays on the core package: the `.xUnitV3` flavor pins a stale `xunit.v3.assert`.
- Major-version bumps of runtime libraries (MailKit/MimeKit 5, Npgsql 12, Serilog.Sinks.File 8) are their own change with a test run, not part of a routine refresh.
- Analyzer packages are referenced once from `Directory.Build.props`. Bump them in a separate change and fix whatever new diagnostics they raise.
- License traps: MediatR 13+ and AutoMapper 15+ are dual-licensed (RPL or commercial), FluentAssertions 8+ and MassTransit 9 are commercial. This repo uses none of them: services are called directly, mapping is Mapperly, tests use `Assert`, and messaging is raw `RabbitMQ.Client`.
- With `TreatWarningsAsErrors`, NuGet audit warnings (NU1901 to NU1904) fail restore. After any package change, `dotnet list PatientBooking.App.slnx package --vulnerable --include-transitive` reports nothing, and the build stays at 0 warnings.
- Tools are local: `.config/dotnet-tools.json` pins `dotnet-ef` 11.x. Run `dotnet tool restore` instead of relying on the global tool.
- Record a new package choice in `docs/decisions/` (from `template.md`) in the same change.
