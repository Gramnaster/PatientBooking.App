# ADR-015: Kafka booking events, JSON contracts and replayable clinic metrics

## Status

Accepted (2026-12-26, Phase 12). On 2026-12-27 JP approved the topic retention (D1), the wait alert (D3) and one replica
for every environment, including production.

## Context

Clinics need daily numbers: bookings, completions, no-shows, waiting time and revenue. Counting them from `Bookings` on
each request repeats work and ties reporting to the booking tables. A stream of booking events lets a separate consumer
keep a small read model, and rebuild it when the calculation changes.

[ADR 014](014-rabbitmq-waitlist-and-outbox-separation.md) already gives the repo a transactional outbox shaped for a
second transport. RabbitMQ keeps the commands, where one worker acts once on each message. Kafka takes the facts, which
stay in the log and can be read again.

## Decision

1. **Events commit with the transition.** Each booking transition adds one `OutboxMessages` row with `Transport = Kafka`
   in its own transaction. Booking never talks to Kafka, so it works while the broker is down.

2. **Six versioned JSON events with CloudEvents headers.** `booking.{created,checked-in,consultation-started,completed,cancelled,no-show}.v1`
   share one record. Each type has a JSON Schema in `docs/schemas/booking-events/`, checked by tests. There is no schema
   registry, because one repo produces and consumes the events.

3. **No direct identifiers.** Events carry clinic and booking ids, times, a duration and a fee. `bookingId` is still
   pseudonymous data, because someone with database access can link it to a patient.

4. **At least once, in no guaranteed order.** Consumers deduplicate by `eventId` and use only values that can be added in any order.

5. **The database decides what was processed.** The projector claims event ids in `ProcessedKafkaEvents` and updates
   `ClinicDailyMetrics` in one transaction, then commits its offsets. A crash in between repeats the batch, and the claims drop it.

6. **`Confluent.Kafka` is used directly.** `Aspire.Confluent.Kafka` registers singletons, but an idempotent producer must
   be rebuilt after a fatal error and a consumer cannot be reused after `Close`. `Aspire.Hosting.Kafka` still runs the local broker.

7. **Kafka is optional.** Without `ConnectionStrings:kafka` nothing connects, and events wait in the outbox. Readiness
   never checks Kafka.

8. **The pending outbox index leads with `Transport`.** Otherwise a Kafka backlog would slow each RabbitMQ claim.

## Settled operating values

**D1, topic retention.** The AppHost and both Compose files set `Kafka__RetentionMs=-1` and `Kafka__RetentionBytes=1073741824`.
Kafka keeps events without a time limit until a partition reaches 1 GiB, so three partitions use about 3 GiB. It deletes only
closed log segments, so a partition can exceed the limit for a while (`inferred`). Metrics can be rebuilt
only from events that Kafka still holds. The alternative was 168 hours, which uses less disk and keeps pseudonymous data
for a shorter time, but a full replay would then erase older metrics.

- The API sets no retention by itself. Without these two settings the broker's defaults apply.
- Changing the setting later does not alter an existing topic.
- Log event 4005 reports records that Kafka removed before the projector read them, but only when partitions are assigned.
  Retention must therefore stay well above the longest expected lag.
- A rebuild must stop when history is missing. The rehearsal refuses when a partition no longer starts at offset 0, or when
  the topic holds fewer records than the event ids already claimed. The runbook has the same two checks.
- Those checks cannot prove that the history is complete. Duplicate records can hide a gap in the count, and an empty
  target database has no claims to compare with.

**D3, wait alert.** `ClinicSlaMonitorWorker` (consumer group `sla-monitor`) sends `ClinicSlaAlert` to admins when a clinic's
average wait over the last 15 minutes exceeds 30 minutes, at most once per clinic per window. `ClinicSla:Window` and
`ClinicSla:MaxAverageWait` change both values, and an invalid value stops the startup.

- The monitor stores nothing. After a restart it reads the last two windows from Kafka again. Committed events restore
  the history without alerting, and only new events less than one window old can alert.
- Offsets are committed right after an alert. A crash in between repeats that alert.
- The average is checked only when a consultation starts. A clinic where nobody is called in raises no alert.
- One late consultation is enough to alert, so the message carries the sample count.
- After a restart an alert can repeat or arrive up to one window late. One restart repeats it at most once, but repeated
  crashes can repeat it more often.
- An alert can also be lost. The reread history can suggest a later last alert than the one really sent, which holds back the
  next alert. If no consultation starts after that, nothing triggers the check again.
- `ClinicSla` has defaults, so the alert is active wherever Kafka is configured.
- The clocks of the API hosts and the broker must agree. A sample from a clock that runs ahead counts longer by that
  difference.

**Replication factor 1.** Each environment runs one broker, so `BookingEventTopicProvisioner` creates the topic with one
replica. An outbox row counts as sent once that broker acknowledges it, so losing the `kafka-data` volume loses those
events. A higher factor needs more brokers and a code change.

## Consequences

### Positive

- A broker outage delays metrics and does not affect booking.
- Duplicate delivery and replay give the same metrics.
- A new calculation can be backfilled from the log, within its retention.

### Negative

- Staging and production each run one more JVM.
- `ProcessedKafkaEvents` is not purged today. It grows by one row per event, and purging it while Kafka still holds the events would let an offset reset count them twice.
- Metrics start at deployment, so an older booking can count as completed without a created count.
- Metrics lag behind the bookings by the relay and consumer delay.

### Mitigations

- The replay runbook checks that the full log is present, and backs up the metrics before deleting them.
- Quarantined and invalid events write an error log with identifiers only.

### Alternatives considered

- **Query `Bookings` for each report.** Simplest, and enough at this size, but it gives no history of transitions.
- **Avro or Protobuf with a schema registry.** Smaller messages for one more service to run.
- **A RabbitMQ queue for metrics.** A consumed queue cannot be replayed.
- **Kafka transactions.** They do not cover PostgreSQL, so the claim table would still be needed.
