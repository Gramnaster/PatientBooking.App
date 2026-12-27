# Realtime clinic operations (`/hubs/clinic-ops`)

The API pushes booking lifecycle changes, queue positions, waitlist offers, and live clinic boards over one
SignalR hub.
The hub is not part of the OpenAPI document, so this page is its contract. Events are hints: they are not
stored or replayed, and the REST API and the database stay the source of truth. Design record:
[ADR 013](decisions/013-partial-gist-slots-and-signalr11-messagepack.md).

## Connecting and authentication

Every connection needs the same JWT access token the REST API accepts. There are no anonymous methods.

- Send the token in the `Authorization: Bearer` header, or in the `access_token` query string parameter.
  Browsers cannot set headers on WebSocket or server-sent events requests, so browser clients use the
  query string. The server reads it only for paths under `/hubs/clinic-ops`, and only when there is no
  `Authorization` header.
- The hub rejects a deleted or locked-out account when it validates the token. The REST API checks
  deletion only.
- Browser origins come from `Cors:AllowedOrigins`. The hub's CORS policy allows credentials, so a
  load balancer's sticky cookie can travel. An empty list denies every cross-origin request.

### The token in the query string

A query string token can end up in logs, so the application handles both of its own sinks
(`measured`, `SignalRClinicOpsResilienceTests`):

- **Traces:** ASP.NET Core 11 records `url.query` with `access_token=REDACTED`. There is no custom
  processor.
- **Logs:** the request-start log from `Microsoft.AspNetCore.Hosting.Diagnostics` includes the query
  string, so `Program.cs` raises that source to `Warning`. The override is applied after
  `ReadFrom.Configuration`, so configuration cannot lower it.

A reverse proxy access log, if you turn one on, records the query string unless you configure it not to
(`inferred`).

## Protocols

The hub speaks JSON and MessagePack. Both carry the same fields.

| | JSON | MessagePack |
|---|---|---|
| Object shape | camelCase property names | array, fields by position |
| `status` | string, for example `"CheckedIn"` | the same string |
| `DateOnly` | `"2026-12-22"` | integer day number (days since 0001-01-01) |
| `TimeOnly` | `"08:00:00"` | integer ticks (100 ns since midnight) |
| `DateTimeOffset` | ISO 8601 string | two-item array: timestamp of the local clock time, offset in minutes |

The .NET MessagePack protocol decodes these for you. A client in another language has to decode them
itself. The server sends offset 0.

Status values are `Scheduled`, `CheckedIn`, `InConsultation`, `Completed`, `Cancelled`, and `NoShow`. A
.NET JSON client needs `JsonStringEnumConverter` on its JSON protocol options.

## Who receives what

The server decides group membership from the database, not from token claims.

| Caller | Group | Receives |
|---|---|---|
| Admin | `admins` | staff events for every clinic |
| Employee | `clinic:{clinicId}` | staff events for their clinic |
| Patient | none, addressed by user id (the `sub` claim) | events about their own bookings and waitlist offers |

An admin who is also an employee joins only `admins`. A staff member who is also the booking's patient
receives `BookingStateChanged` twice, once through each audience, so handlers must be idempotent.

## Client events

Field order in these tables is the MessagePack array order. No payload carries personal data.

### `BookingStateChanged`

Sent to staff and to the booking's patient after a booking write commits.

| # | Field | Type |
|---|---|---|
| 0 | `clinicId` | int |
| 1 | `date` | DateOnly (UTC appointment date) |
| 2 | `bookingId` | int |
| 3 | `bookingNumber` | string |
| 4 | `status` | string |

### `QueuePositionUpdated`

Sent to the patient of each waiting (`CheckedIn`) booking for that clinic and date, after a check-in or a
started consultation. The position starts at 1 and follows check-in time, then booking id. It is advisory:
concurrent check-ins can deliver positions that are briefly out of date.

| # | Field | Type |
|---|---|---|
| 0 | `clinicId` | int |
| 1 | `date` | DateOnly |
| 2 | `bookingId` | int |
| 3 | `position` | int |

### `ClinicBoardUpdated`

Sent to staff when a clinic's board for a date changes.

| # | Field | Type |
|---|---|---|
| 0 | `clinicId` | int |
| 1 | `date` | DateOnly |

### `WaitlistOfferReceived`

Sent to the patient after a freed slot is offered to them. Accept it with
`POST /api/waitlist/{waitlistEntryId}/accept` before `offerExpiresAtUtc`. An offer does not reserve the
slot, so an accept can still return `409 bookings.slot-unavailable`. The offer is also emailed and listed in
`GET /api/waitlist/mine`, which covers a client that was offline when the event was sent.

The accept call takes an optional body, `{ "offerExpiresAtUtc": "..." }`. When the value differs from the
open offer's, it returns `409 waitlist.offer-changed` and books nothing. Both sides are truncated to the
millisecond before comparing, so a value that went through a millisecond date type such as the JavaScript
`Date` still matches.

| # | Field | Type |
|---|---|---|
| 0 | `waitlistEntryId` | int |
| 1 | `clinicId` | int |
| 2 | `slotStartUtc` | DateTimeOffset |
| 3 | `slotEndUtc` | DateTimeOffset |
| 4 | `offerExpiresAtUtc` | DateTimeOffset |

### `ClinicKpiTick`

Sent to staff after today's totals for a clinic change (today in UTC). It only arrives when Kafka is configured. Every
tick carries the day's running totals, so a client can ignore a missed tick. Read
`GET /api/clinic/{clinicId}/analytics` on connect and reconnect.

Ticks can arrive out of order. For two ticks of the same clinic and day:

1. Keep the one with the larger counts. Counts only grow within a day.
2. When every count matches, keep the later `updatedAtUtc`. A consultation start changes the average wait without
   raising any count.
3. When the counts and `updatedAtUtc` both match but another value differs, read the HTTP endpoint again.
   `updatedAtUtc` is the time of the newest event counted, so an event that arrives late does not move it.

| # | Field | Type |
|---|---|---|
| 0 | `clinicId` | int |
| 1 | `date` | DateOnly |
| 2 | `createdCount` | int |
| 3 | `checkedInCount` | int |
| 4 | `completedCount` | int |
| 5 | `cancelledCount` | int |
| 6 | `noShowCount` | int |
| 7 | `averageWaitSeconds` | double, null without samples |
| 8 | `confirmedRevenue` | decimal (a number in JSON, a string in MessagePack) |
| 9 | `updatedAtUtc` | DateTimeOffset |

### `ClinicSlaAlert`

Sent to admins when a clinic's average wait over the last 15 minutes exceeds 30 minutes. While the server keeps running, a
clinic gets at most one alert in that time. Both numbers are defaults that settings can change, so show the values from the
message. It only arrives when Kafka is configured.

| # | Field | Type |
|---|---|---|
| 0 | `clinicId` | int |
| 1 | `averageWaitSeconds` | double |
| 2 | `thresholdSeconds` | double |
| 3 | `waitSampleCount` | int, consultations in the average |
| 4 | `windowStartUtc` | DateTimeOffset |
| 5 | `windowEndUtc` | DateTimeOffset |

The alert is a hint and can be lost, repeated or late. The server stores no alerts, so a client that was offline cannot
fetch the ones it missed.

- Ignore an alert whose `clinicId` and `windowEndUtc` you have already shown. This removes identical repeats only. After a
  server restart, an alert for the same long wait can carry a different `windowEndUtc`.
- Say what happened and what to do next, for example "Clinic 12: average wait 42 minutes over the last 15 minutes, from 3
  patients. The limit is 30 minutes." Link to that clinic's board.
- Show the sample count, because one late patient is enough to raise an alert.
- Do not show the alert as an ongoing state. No message says that the wait is back to normal.
- For screen readers, add the text to an existing `role="status"` region. Do not move focus, rely on colour alone or
  remove the alert on a timer.

## Board stream: `StreamClinicBoard`

`StreamClinicBoard(int clinicId, DateOnly date)` streams `ClinicBoardSnapshotDto` values to admins and to
employees of that clinic. It yields the current board at once, then a fresh one after each change, and at
least every 30 seconds. Changes that arrive close together produce one snapshot. Every snapshot checks the
caller's access again. Any date is allowed.

| # | Snapshot field | Type |
|---|---|---|
| 0 | `clinicId` | int |
| 1 | `date` | DateOnly |
| 2 | `openTime` | TimeOnly or null |
| 3 | `closeTime` | TimeOnly or null |
| 4 | `slots` | array of slots |

| # | Slot field | Type |
|---|---|---|
| 0 | `bookingId` | int |
| 1 | `bookingNumber` | string |
| 2 | `status` | string |
| 3 | `appointmentStartUtc` | DateTimeOffset |
| 4 | `appointmentEndUtc` | DateTimeOffset |
| 5 | `checkedInAtUtc` | DateTimeOffset or null |
| 6 | `consultationStartedAtUtc` | DateTimeOffset or null |
| 7 | `completedAtUtc` | DateTimeOffset or null |
| 8 | `queuePosition` | int or null |

Cancelled bookings are left out. No-shows are included.

The stream fails with a `HubException`: `Forbidden` when the caller may not see the clinic or loses that
access, `Too many board streams on this connection.` at the stream cap, or the problem detail when the
board cannot be read (for example, an unknown clinic).

## Reconnecting

Events sent while you were disconnected are gone. After a reconnect, read
`GET /api/clinic/{clinicId}/board?date=yyyy-MM-dd` (admins and employees; same field names as the
snapshot), then start the stream again. Patients read their bookings through the REST API.

The server allows stateful reconnect for brief drops. A client has to opt in, and you still need the REST
fallback.

## Token expiry and refresh

The connection closes when its token expires (15 minutes by default, `JwtSettings:DurationInMinutes`). The
hub supports SignalR 11 authentication refresh, so a client can present a new access token without
reconnecting. The server accepts it only if it has the same `sub` and the account is not deleted or locked
out. It then reloads groups and cancels any stream the caller may no longer see. The hub does not check
refresh tokens.

In .NET, `WithAuthenticationRefresh` configures this, and `AccessTokenProvider` must return a current
token each time it is called.

## Revocation

These actions close all of the affected user's hub connections:

- deleting your account, or an admin deleting a user
- deleting an employee
- moving an employee to another clinic
- revoking a session

Know the limits:

- After a session revoke, a client that still holds an unexpired access token can reconnect until it
  expires, up to 15 minutes.
- Password reset, two-factor changes, and refresh token reuse detection revoke refresh tokens but do not
  close hub connections. Those connections end at token expiry.
- A lockout blocks new connections and refreshes and ends board streams at their next snapshot. An open
  connection keeps receiving pushed events until its token expires.
- With several instances, a revoke travels over Valkey. If it is lost, the other instance's connection
  lasts until refresh or expiry. Board streams still check access on every snapshot.

## Limits

| Limit | Value |
|---|---|
| Connections per user, per API instance | 5 (the next one is closed) |
| Board streams per connection | 3 |
| HTTP requests to `/hubs*` per client IP | 30 per minute, then `429` |

The rate limit counts negotiate and connect requests, and also every long-polling or server-sent events
request. Clients behind one NAT share it. Prefer WebSockets.

## Scaling out

With `ConnectionStrings:cache` set, instances relay events, board changes, and revocations to each other
over Valkey pub/sub. It fails open: local delivery keeps working during a Valkey outage, and messages for
other instances are lost. Without the connection string, delivery is local only.

The server also drops the oldest queued event when more than 1024 are waiting to be sent, and gives each
destination 2 seconds per send. More than one instance needs sticky sessions, see
[deployment.md](deployment.md#phase-10-realtime-hub-and-booking-lifecycle-migration).

## .NET client example

Needs `Microsoft.AspNetCore.SignalR.Client` and `Microsoft.AspNetCore.SignalR.Protocols.MessagePack`. The
record types are your copies of the contracts, with matching `[MessagePackObject]` keys.

```csharp
await using HubConnection connection = new HubConnectionBuilder()
    .WithUrl(
        new Uri(apiBaseUrl, "/hubs/clinic-ops"),
        options => options.AccessTokenProvider = () => tokens.GetAccessTokenAsync()
    )
    .AddMessagePackProtocol()
    .WithAutomaticReconnect()
    .Build();

connection.On<BookingStateChangedEvent>("BookingStateChanged", OnBookingChanged);
connection.On<QueuePositionUpdatedEvent>("QueuePositionUpdated", OnQueuePosition);
connection.On<ClinicBoardUpdatedEvent>("ClinicBoardUpdated", OnBoardChanged);
connection.On<WaitlistOfferReceivedEvent>("WaitlistOfferReceived", OnWaitlistOffer);

await connection.StartAsync(ct);

// Staff only.
await foreach (var board in connection.StreamAsync<ClinicBoardSnapshotDto>("StreamClinicBoard", clinicId, date, ct))
{
    Render(board);
}
```
