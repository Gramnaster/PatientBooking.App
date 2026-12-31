---
paths:
  - "**/*.csproj"
  - "Directory.Packages.props"
  - "Directory.Build.props"
  - ".config/dotnet-tools.json"
  - "global.json"
description: >
  Versions, pins and license traps.
---

# Packages

- Resolve versions from NuGet, never memory. Stable only; `Microsoft.*` and `System.*` stay on
  11.x. Upgrades and analyzer or major bumps are their own change with a test run.
- `Npgsql` matches the EF provider's release. `Microsoft.Bcl.Cryptography` is lifted to 11.x only
  to clear NU1903. `TngTech.ArchUnitNET` stays core: `.xUnitV3` pins a stale `xunit.v3.assert`.
- Transitive pinning is on, so a `PackageVersion` also pins transitive packages.
- Commercial: MediatR 13+, AutoMapper 15+, FluentAssertions 8+, MassTransit 9.
- After a change, the vulnerable-package scan (`--include-transitive`) reports nothing.
- Tools are local: `dotnet tool restore`.
- Record a new package choice in `docs/decisions/` from `template.md`.
