# ADR-013: Partial GiST booking slots and SignalR 11 with MessagePack

## Status

Accepted (2026-12-22, Phase 10)

## Context

Bookings gained a lifecycle (`Scheduled`, `CheckedIn`, `InConsultation`, `Completed`, `Cancelled`,
`NoShow`) and a duration of 15 to 120 minutes. The unique index on `(ClinicId, AppointmentStartUtc)` only
stopped two bookings with the same start, so it could not stop `10:00-10:30` and `10:15-10:45`. Staff also
needed a live view of a clinic's day, and waiting patients a queue position, without polling.

## Decision

1. **Slots are ranges the database excludes.** `Booking` stores `AppointmentStartUtc` and
   `AppointmentEndUtc`, PostgreSQL generates `AppointmentPeriod` (`tstzrange`), and
   `EX_Bookings_ClinicId_AppointmentPeriod` is a GiST exclusion on `(ClinicId =, AppointmentPeriod &&)`
   over rows where `DeletedAtUtc IS NULL AND Status <> 'NoShow'`. Cancelled rows and no-shows release
   their time. The constraint needs `btree_gist`, which is a trusted extension, so a database owner that
   is not a superuser can create it (`measured` on `postgres:18.7-alpine`).

2. **Two invariants sit beside it.** `CK_Bookings_AppointmentEndAfterStart`, and
   `CK_Bookings_CancelledIffDeleted`, which keeps `Status = 'Cancelled'` and `DeletedAtUtc` in step.
   `Booking` carries a shadow `xmin` row version, so two concurrent transitions cannot both win.

3. **Conflicts check for an idempotent replay first.** On any recognised placement conflict (`23P01` on
   the exclusion, `23505` on the idempotency, booking number, or first-time indexes, or `40P01`),
   `BookingPlacement` clears the change tracker and looks up the idempotency key before it decides.
   PostgreSQL reports whichever index it checks first, in OID order, so a replayed request can surface as
   a slot conflict. The replay lookup also matches the patient and the clinic, so one key cannot return
   another clinic's booking.

4. **The board is read with raw Npgsql.** `ClinicBoardReadStore` runs one command that computes queue
   positions with `row_number` and selects no personal columns.

5. **SignalR 11 with JSON and MessagePack.** `/hubs/clinic-ops` carries integer-keyed contracts with
   `MessagePack` 2.5.307. `SubUserIdProvider` maps users by the `sub` claim, because `MapInboundClaims`
   is `false`. The hub has its own `SignalRCors` policy (same origins as the REST policy, plus
   credentials). `ClinicBoardInvalidationBus` wakes server streams when a board changes.

6. **Our own Valkey pub/sub instead of the SignalR Redis backplane the plan named.** The code records one
   reason: the stock backplane closes new connections while Redis is down, and here local delivery must
   never depend on Valkey. The channel also carries board-dirty and revoke-user signals, which the stock
   backplane would not deliver to our server streams or connection registry (`inferred`). The cost is
   that we own the relay code, and events published during a Valkey outage are lost.

7. **Accepted behavior and limits.**
   - Lockout is checked at token validation on the hub path only.
   - Revoking a session closes the user's connections, but an unexpired access token (15 minutes by
     default) can reconnect until it expires. A lost cross-instance revoke lasts until refresh or expiry.
     Board streams check access on every snapshot.
   - Queue positions are advisory under concurrent check-ins.
   - The hub limit of 30 requests per minute per IP also counts long-polling and server-sent events
     requests, and clients behind one NAT share it.
   - Each destination send is bounded at 2 seconds with its own failure handling, so a stalled staff send
     cannot skip the patient's event.
   - Admins join only the `admins` group. A staff member who is also the booking's patient gets an event
     through both audiences, so clients must handle events idempotently.

8. **YamlDotNet is pinned to 18.1.2** to clear `GHSA-r5w3-c3gf-w53h` from the Aspire dependency chain.
   Drop the pin once Aspire ships 18.1.2 or later.

## Measurements

60-slot `ClinicBoardSnapshotDto` (`measured`, `PatientBooking.Benchmarks`): JSON 17390 bytes UTF-8,
MessagePack 2942 bytes.

| Method | Mean | Error | StdDev | Ratio | Allocated |
|---|---|---|---|---|---|
| DeserializeJson | 41.280 us | 26.1350 us | 1.4325 us | 1.00 | 24.73 KB |
| DeserializeMessagePack | 12.711 us | 5.3352 us | 0.2924 us | 0.31 | 13.27 KB |
| SerializeJson | 19.928 us | 1.7924 us | 0.0982 us | 1.00 | 17.01 KB |
| SerializeMessagePack | 6.779 us | 0.5016 us | 0.0275 us | 0.34 | 2.9 KB |

BenchmarkDotNet 0.15.8, ShortRun (3 iterations), in-process, i9-12900HX, .NET 11.0.1, Windows 11.
Caveats: the error bars are wide; this is the payload only, with no hub envelope; the JSON side is
source-generated while the hub's JSON protocol uses reflection metadata, so the hub's own JSON cost was
not measured (the bytes are identical).

Wire bytes seen in the hub tests, JSON / MessagePack (`measured`):

| Message | JSON | MessagePack |
|---|---|---|
| `BookingStateChanged` | 151 | 50 |
| `ClinicBoardUpdated` | 91 | 33 |
| One-slot board snapshot | 411 | 80 |
| `QueuePositionUpdated` | 121 | 37 |

## Consequences

### Positive
- Overlapping bookings are impossible, whatever the application code does.
- A Valkey outage costs cross-instance delivery, not connections or writes.
- MessagePack payloads are much smaller than JSON.

### Negative
- The constraint and `btree_gist` live in migration SQL, which the EF model does not describe.
- Pushed events can be lost or duplicated, so clients need the REST board and idempotent handlers.
- Positional MessagePack contracts make field order part of the public contract.
- The migration rewrites `Bookings` under an `ACCESS EXCLUSIVE` lock and its `Down` discards data, see
  [deployment.md](../deployment.md#phase-10-realtime-hub-and-booking-lifecycle-migration).

### Mitigations
- [realtime.md](../realtime.md) documents the contract and the reconnect fallback.
- The migration fails loudly and rolls back if active bookings already overlap.
- Add new MessagePack fields only at the end, with a new `[Key(n)]`.

### Alternatives considered
- **Application-side overlap check.** It loses the race between two requests.
- **`Microsoft.AspNetCore.SignalR.StackExchangeRedis`.** Rejected for the reasons in decision 6.
- **JSON only.** Simpler for clients, but larger payloads. Both protocols stay enabled.
