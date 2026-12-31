---
paths:
  - "**/*.cs"
  - "PatientBooking.Benchmarks/**"
description: >
  Latency targets and measured optimization.
---

# Performance

- p99 targets: under 100 ms for single-entity and list reads, under 300 ms for joins. Over 500 ms
  is a bug.
- Measure before optimizing (`BenchmarkDotNet`, `EXPLAIN (ANALYZE)`, `k6`).
- Sibling collection `Include`s multiply rows: use `AsSplitQuery()`.
- Cache with `HybridCache`.
- Compiled queries, pooling and `ValueTask` only on measured hot paths.
