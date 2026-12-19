---
alwaysApply: true
description: >
  Defines the priority order for resolving trade-offs when writing or
  refactoring code — what wins when two concerns pull in different directions.
---

# Priority Order

When a change could be made multiple ways and the "right" approach isn't obvious, resolve it using this order. A higher item wins when it conflicts with a lower one.

1. **Correctness** — the code does what it's supposed to do, including edge cases, concurrency races, and state invariants. Fast and wrong is still wrong.
2. **Security & Safety** — no injection, no auth or tenant bypasses, no leaked secrets or PII, no unsafe proxy/token assumptions. Fast and exploitable is unacceptable.
3. **Performance** — minimize allocations, reflection, SQL round trips, and memory footprint under .NET 11 Tiered JIT + Dynamic PGO, backed by measurements (`BenchmarkDotNet`, `EXPLAIN (ANALYZE)`, `pg_stat_statements`, `k6`, `docker stats`).
4. **Simplicity (Readability & Testability)** — the most direct, readable, testable design that still satisfies 1, 2, and 3. Avoid speculative abstractions and wrappers that add indirection without improving correctness, security, or measured performance.

## How to apply

- **DON'T** weaken correctness checks, transaction boundaries, input validation, or security controls for a micro-optimization. `security.md` and correctness invariants always beat `performance.md`.
- **DO** design hot paths cleanly from the start when zero-overhead platform features exist (`Span`, source-generated JSON/logging/mapping, `NoResetOnClose`, `NpgsqlBatch`, `EF.CompileAsyncQuery`, `HybridCache`, pooled buffers), and back performance claims with real measurements.
- **DON'T** introduce speculative abstractions or extra layers that neither enforce a correctness/security boundary nor improve a measured cost.
- **DO** keep code readable and directly testable (explicit DI, small focused units, no hidden global state) so both humans and coding agents can verify behavior quickly.
- When two rule files disagree in a specific case, this ordering is the tiebreaker — e.g. a security requirement (`security.md`) always wins over a performance shortcut (`performance.md`).
