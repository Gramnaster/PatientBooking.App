# Manual database migrations

## Initial admin account

In Dokploy's Compose **Environment** editor, supply these private values before deploying:

```dotenv
ADMIN_SEED_EMAIL=your-unused-admin-email@example.com
ADMIN_SEED_PASSWORD='replace-with-a-strong-unique-password'
ADMIN_SEED_FIRST_NAME=YourFirstName
ADMIN_SEED_LAST_NAME=YourLastName
```

Do not register this email through the public API first. Startup creates the Identity
account with a hashed password, confirmed email, patient profile/MRN, and admin profile/number
in one transaction. It sends no confirmation email. The configured password must satisfy
the application's Identity password policy. Keep real values out of Git and logs.

Deploy the commit containing the Compose mappings. Ensure database migrations have been
applied first; the recovery migrator skips admin bootstrap if the API cannot start.
Log in through `/api/Auth/login` using the configured credentials after deployment.

Later startups leave the same admin and password unchanged. Remove `ADMIN_SEED_PASSWORD`
from Dokploy after successful creation and redeploy to remove it from the container environment;
retain the email to check the admin identity on subsequent startups. Password changes use
the account's password-reset flow, not deployment settings.

An existing non-admin account with that email logs an error and skips admin creation;
the API still starts. Use an unused email and redeploy to create the admin.
A different existing admin or multiple admins still causes startup to fail.
No existing user is silently promoted, deleted, or demoted.
An empty admin email disables bootstrap. Existing volumes and account records are preserved.

## Apply migrations

Deploy the latest code through Dokploy, open the **api** container terminal (Dokploy opens
in `/`, not `/app`), and run:

```sh
cd /app && dotnet PatientBooking.Api.dll --migrate
```

No VPS SSH session, Compose project name, or `.env` path is needed in that terminal.
The command inherits the API container's environment, including the database connection
string and protection keys. It applies pending migrations included in the deployed image,
then exits without starting another web server or running the admin-seed block.
Normal deployment and API startup do not apply migrations automatically.

Success prints `Database migrations completed successfully.` Failure logs the exception
and exits with code 1. Running it again applies only migrations still pending. The `postgres`
service creates `PatientBookingDb` on its first boot (`POSTGRES_DB`), so the migrator never has to.
Check `/api/clinic` after the command succeeds.

### PostgreSQL 18 first deploy and cutover from SQL Server (Phase 8)

The root `docker-compose.yml` runs `postgres:18.7-alpine` as service `postgres` (no host port, volume
`postgres-data` mounted at `/var/lib/postgresql`, healthcheck `pg_isready -h 127.0.0.1`). The API and the
`migrator` wait for it to be healthy. Nothing is converted from SQL Server: the new volume starts empty and the
old data stays where it is.

1. In Dokploy's **Environment** editor, remove `MSSQL_SA_PASSWORD` and add `POSTGRES_USER` and
   `POSTGRES_PASSWORD`. Compose refuses to start without both. Use an alphanumeric or hex password
   (`openssl rand -hex 24`): `;`, `=`, `$`, quotes, and leading or trailing spaces break the plain
   connection string or Compose interpolation. Never commit the values.
2. Deploy so `postgres` becomes healthy, but do not send traffic to the API yet.
3. Run the migrator once before the API handles requests: `cd /app && dotnet PatientBooking.Api.dll --migrate` in the
   `api` terminal, or the `migrator` service from the `tools` profile. It applies the single `InitialPostgres`
   migration. The migration runs `CREATE COLLATION`, which needs `CREATE` on schema `public`, so the migrator
   login must own the database. `POSTGRES_USER` does, because the image creates `POSTGRES_DB` for it.
4. Start or restart the `api`. Admin seeding runs against an empty database, so supply the `ADMIN_SEED_*`
   values from "Initial admin account" again. Patients, clinics, and bookings from SQL Server are not carried
   over.
5. Check `/health/ready` (it now checks PostgreSQL) and `/api/clinic`.

The old VPS `sqlserver-data` volume is not touched by this deploy. Dropping it is a manual step for JP, taken only
after the new database is confirmed healthy and nothing needs the old data. Do not script or automate it.

Concurrent writes that lose an optimistic-concurrency race, a serialization failure (`40001`), or a deadlock
(`40P01`) return `409` with `extensions.code` `database.concurrency-conflict`, so a client can retry.

Create new migrations locally using EF tooling and commit them before deployment. This
command only applies migrations; it does not generate them or support rollback targets.
Review schema changes before running them, and avoid serving requests during changes
incompatible with the running API.

If the API cannot stay running (for example, configured admin seeding needs the missing
database), use the optional `migrator` Compose service from the deployment directory with
the same project and environment as Dokploy. It runs the same manual command. Redeploy
or restart the API after that succeeds.

### Locating the Dokploy project directory (VPS SSH)

The `migrator` service needs the real Compose project name and the directory holding
`docker-compose.yml` and `.env` - guessing these (for example, assuming they sit in the
SSH user's home directory) produced `couldn't find env file: /home/jpcvillalon/.env` on
2026-09-08. Dokploy's on-disk layout is undocumented and version-dependent, so discover
these values instead of guessing a path.

**Four things to keep distinct**, because they are not the same thing and a fix aimed at
the wrong one silently does nothing:

1. **Repository Compose configuration** - this repo's `docker-compose.yml`. It has no
   `labels:` block for Traefik on the `api` service.
2. **Dokploy's effective deployment configuration** - what Dokploy actually runs. For a
   Compose app, [Dokploy adds domain routing as Traefik Docker labels, generated and
   applied automatically](https://docs.dokploy.com/docs/core/docker-compose) - "All label
   generation... is handled automatically by Dokploy." Dokploy does not support a
   `docker-compose.override.yml`; it works from the one compose file, meaning it injects
   those labels into the spec it deploys rather than layering a second file on top. This
   is why the repo's own file shows no labels even though routing works.
3. **The currently running container's actual configuration** - inspectable read-only
   right now via `docker inspect`. This is the only one of the four you can check directly
   without guessing what Dokploy or git will do next.
4. **Facts that require VPS inspection** - the real project name, working directory, and
   full compose file list; whether any other app shares this VPS's Traefik; whether the
   host has public IPv6 exposure. None of these should be assumed.

**Primary discovery - Dokploy's own Advanced tab (Dokploy UI, read-only).** Open this
app in Dokploy, go to **Advanced**, and read the command shown there (a "Custom Command"
toggle, off by default, reveals the exact default command Dokploy runs when you turn it
on to edit it - read it, then turn it back off without saving if you only wanted to look).
This string is Dokploy's own authoritative project name (`-p <name>`) and compose file
list (`-f <file>`, possibly more than one `-f`) - not a guess, and not something `docker
inspect` can be wrong about. **Record the exact current toggle state and, if on, the exact
current command text before changing anything** - step 7 below needs to restore this.

**Cross-check - Docker's own Compose labels (VPS SSH).** Confirms the Advanced tab's
values from the running container's actual side, and is the only option if the Advanced
tab's command differs from what's actually running (for example, after a manual change):

```sh
docker ps --filter "name=api" --format '{{.Names}}\t{{.Image}}\t{{.Status}}'
```
Expected: one row for the running API container (e.g. `patientbooking-api-qns9o0-api-1`).
Substitute its name for `<api-container>` below.

```sh
docker inspect <api-container> --format \
  'project={{ index .Config.Labels "com.docker.compose.project" }}
working_dir={{ index .Config.Labels "com.docker.compose.project.working_dir" }}
config_files={{ index .Config.Labels "com.docker.compose.project.config_files" }}'
```
Expected: three non-empty lines. `project` is the exact value for `-p`. `working_dir` is
the directory containing `docker-compose.yml` and Dokploy's generated `.env` (Dokploy
writes `.env` next to the compose file it runs). `config_files` confirms the compose
file's exact name(s)/path(s) - if it lists more than one file, every `-f <compose-file>`
below stands for all of them, in the same order, not just `docker-compose.yml`. These are
standard Compose-assigned container labels, not a Dokploy-specific convention, so this
keeps working across Dokploy versions. If this disagrees with the Advanced tab's command,
stop and reconcile why before proceeding - one of the two is stale.

Verify both required files actually exist before using them:
```sh
cd <working_dir>
ls -la docker-compose.yml .env
```
Expected: both listed with a non-zero size. If `.env` is missing or empty, stop - do not
run the migrator, since it would start without the database password/JWT/lookup-protection
keys and either fail immediately or, worse, resolve them from the wrong values. Do not
print the file's contents; `ls -la` confirms existence and size without exposing secrets.

Every VPS-SSH command in this document that references `<project-name>`, `<working_dir>`,
or `<compose-file>` assumes this discovery has been run once for the current session.
**Do not use `git reset --hard` or any other command that rewrites `docker-compose.yml`
inside `<working_dir>` by hand** - see step 7 below for why that specifically destroys
Dokploy's injected Traefik labels, and how the cutover advances the code instead.

The command uses EF Core's [MigrateAsync API](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying#apply-migrations-at-runtime).
The standard [dotnet ef CLI](https://learn.microsoft.com/en-us/ef/core/cli/dotnet)
requires SDK/tooling and project files that are not included in this runtime image.

## Public URL, CORS, and HSTS

Supply `PUBLIC_BASE_URL` in Dokploy's Compose **Environment** editor before deploying:

```dotenv
PUBLIC_BASE_URL=https://api.example.com
```

Compose maps it to `App__PublicBaseUrl`. Email confirmation and password-reset links are built
from it instead of the request's `Host` header. Outside Development the API refuses to start
unless it is an exact `https` origin: scheme, host, and optional port, with no path, query, or
fragment (a trailing slash is ignored). The `migrator` service does not need it, because
`--migrate` exits before the host starts and runs that validation.

CORS is closed by default: `Cors:AllowedOrigins` is empty, so browsers on other origins cannot
call the API. To allow a browser client, add an exact origin to the `api` service in
`docker-compose.yml`, for example `Cors__AllowedOrigins__0: ${CORS_ALLOWED_ORIGIN_0}`, and set
`CORS_ALLOWED_ORIGIN_0` in Dokploy. Do not add that mapping with an empty value: binding turns it
into an empty entry, and startup rejects it. Credentials are never allowed (the API is Bearer-only).

HSTS (`Strict-Transport-Security`, 30-day default) is sent outside Development. It runs after
`UseForwardedHeaders`, so it sees Traefik's `X-Forwarded-Proto: https`.

The container also serves `/health/live` (no dependencies) and `/health/ready` (checks PostgreSQL,
503 when it cannot connect). Both are anonymous, skip rate limiting, and are not in OpenAPI.

## Valkey cache, trusted proxies, and passkeys (Phase 9)

Phase 9 adds two required variables to each Dokploy Compose **Environment** (Staging and Production):

```dotenv
TRUSTED_PROXY_CIDR=10.0.1.0/24
VALKEY_PASSWORD=
```

- `TRUSTED_PROXY_CIDR` is the network of Dokploy's Traefik proxy. Compose maps it to
  `ForwardedHeaders__TrustedProxies__0`, and only peers in that network may supply `X-Forwarded-*`
  headers. It is already saved in both Dokploy environments. The API refuses to start outside Development
  without at least one valid CIDR, and Compose fails with `set TRUSTED_PROXY_CIDR` when it is missing.
- `VALKEY_PASSWORD` must be set in both environments **before** deploying the commit that contains the
  Valkey service. Generate a random alphanumeric or hex value on your machine (for example
  `openssl rand -hex 24`) and paste it into Dokploy without printing it anywhere else; avoid commas, `;`,
  `$`, `=`, and spaces, because the value is embedded in the cache connection string. Compose fails with
  `set VALKEY_PASSWORD` when it is missing. Use a different value per environment.

The `valkey` service (`valkey/valkey:9.2.2-alpine`) is internal-only: it publishes no port and the API
reaches it by service name (`ConnectionStrings__cache`). It holds clinic catalog cache entries and
single-use passkey challenges, never PII or credentials. If it is down, cached reads fall back to the
in-process cache and PostgreSQL, but the passkey routes return `503` with `auth.passkeys-unavailable`.
The compose changes (Valkey service, `ConnectionStrings__cache`, `ForwardedHeaders__TrustedProxies__0`) must be
in `docker-compose.yml` and `docker-compose.staging.yml`, and both variables set in Dokploy, before the first
deploy that carries this phase: the API refuses to start without a trusted-proxy CIDR.

The `AddIdentityPasskeys` migration adds the `AspNetUserPasskeys` table, so the first production deploy that carries
it needs the manual step from "Apply migrations" above:

```sh
cd /app && dotnet PatientBooking.Api.dll --migrate
```

Prefer running it before traffic switches to the new image, with the `tools`-profile migrator on the target
digest. Running it from the `api` terminal after the deploy also works, but the passkey routes fail until it
has run, and `/health/ready` checks database connectivity only, so it will not warn you. Staging applies it
automatically.

## Phase 10: realtime hub and booking lifecycle migration

Phase 10 adds the SignalR hub at `/hubs/clinic-ops` ([realtime.md](realtime.md)) and the migration
`AddBookingLifecycleAndRangeExclusion`.

### Proxy and origins

- Traefik passes WebSocket upgrades through without extra configuration.
- The hub's `SignalRCors` policy reads the same `Cors:AllowedOrigins` as the REST API
  (`Cors__AllowedOrigins__0: ${CORS_ALLOWED_ORIGIN_0}`, see "Public URL, CORS, and HSTS"). The root
  `docker-compose.yml` does not map it yet, so browser clients on another origin are denied until you add it.
- One `api` replica needs nothing else. With more than one, turn on sticky sessions in the proxy so a
  client's negotiate, connect, and refresh requests reach the same instance, and keep
  `ConnectionStrings:cache` set so instances relay events.

### Before you migrate

The migration:

- creates the `btree_gist` extension (trusted, so the database owner can create it without superuser),
- sets `lock_timeout = '10s'`, so it fails instead of queueing behind a long transaction,
- holds an `ACCESS EXCLUSIVE` lock on `Bookings` while it rewrites the table, which blocks reads and writes,
- raises an exception and rolls back if two active bookings at one clinic overlap. Existing bookings get
  an end 30 minutes after their start.

Check for overlaps first. This read-only query runs against the schema as it is before the migration and
must return no rows:

```sql
SELECT a."ClinicId",
       a."Id" AS "FirstId",  a."AppointmentStartUtc" AS "FirstStart",
       b."Id" AS "SecondId", b."AppointmentStartUtc" AS "SecondStart"
FROM "Bookings" a
JOIN "Bookings" b
  ON b."ClinicId" = a."ClinicId"
 AND b."Id" > a."Id"
 AND a."AppointmentStartUtc" < b."AppointmentStartUtc" + interval '30 minutes'
 AND b."AppointmentStartUtc" < a."AppointmentStartUtc" + interval '30 minutes'
WHERE a."DeletedAtUtc" IS NULL
  AND b."DeletedAtUtc" IS NULL;
```

Resolve any row it returns through the application before you continue.

### Production steps

1. Take a `pg_dump` backup, see
   [Backup and restore rehearsal](#backup-and-restore-rehearsal-postgresql-18).
2. Run the overlap query.
3. Apply the migration by hand on the new image (see "Apply migrations"):

   ```sh
   cd /app && dotnet PatientBooking.Api.dll --migrate
   ```

Staging applies it automatically.

### Keep the deploy window short

The old and new code do not both work against either schema:

| State | What fails |
|---|---|
| New code, before `--migrate` | booking queries, with `42703` (undefined column) |
| Old containers, after `--migrate` | booking inserts, with `23502` (no value for `AppointmentEndUtc`); cancels, on `CK_Bookings_CancelledIffDeleted` |

Drain old instances, migrate, and start the new image with as little time between as you can.
`/health/ready` checks database connectivity only, so it will not warn you about a missing migration.

Rolling back the image alone does not work after the migration, for the reasons in the table. The
migration's `Down` discards the lifecycle data (status, end times, and timestamps), and it fails if a
no-show and a rebooking share one start time. Restoring the backup is the other way back.

## Phase 11: waitlist and workflow outbox

Phase 11 adds the slot waitlist and the migration `AddWaitlistAndWorkflowOutbox`. Design:
[ADR 014](decisions/014-rabbitmq-waitlist-and-outbox-separation.md).

### Migration

The migration only adds tables (`WaitlistEntries`, `OutboxMessages`, `InboxMessageConsumers`) and their
indexes. It changes no existing table, so the previous image keeps working on the migrated schema (`inferred`).

1. Take a `pg_dump` backup, see
   [Backup and restore rehearsal](#backup-and-restore-rehearsal-postgresql-18).
2. Apply the migration by hand on the new image (see "Apply migrations"):

   ```sh
   cd /app && dotnet PatientBooking.Api.dll --migrate
   ```

Until step 2 runs on the new image, booking cancellation and every waitlist route fail with `42P01`
(undefined table), and the workflow dispatcher logs errors. `/health/ready` checks connectivity only, so it
will not warn you. Running the migration first, with the `tools`-profile migrator on the target digest, avoids
that window. Staging applies it automatically.

To roll back, set `API_IMAGE` to the previous digest and leave the new tables in place.

### Queues

The API declares its workflow topology itself, arguments included, so there is no `rabbitmqctl` step. The
`email-delivery-retry-limit` policy below is still required for email and does not match these queues.

| Queue | Purpose |
|---|---|
| `waitlist-matching` | freed slots and expired offers waiting to be processed, 10 delivery attempts |
| `waitlist-offer-expiry` | live offers, held until `Waitlist:OfferTtl` passes. It has no consumer, which is expected |
| `waitlist-matching.failed` | malformed messages and messages that used up their attempts |

Nothing consumes `waitlist-matching.failed`. Look at it after an incident with the management UI's **Get
messages** (ack mode "Nack message requeue true"). After fixing the cause, republish a message to the
`patientbooking.workflows` exchange with its original `message_id`, body, and first routing key (from
`x-death`), then remove it from the failed queue. The inbox drops it if it was already processed. This replay
has not been rehearsed on a live broker.

### Changing the offer lifetime

`Waitlist__OfferTtl` defaults to `00:15:00` and accepts 1 second to 1 day. The value is also the delay queue's
`x-message-ttl`, which cannot change on an existing queue. The API's declaration then fails with
`PRECONDITION_FAILED`, and offers stop while bookings and email keep working. To change it:

1. Stop the API. Messages already in the delay queue still expire into `waitlist-matching`.
2. Wait for `waitlist-offer-expiry` to reach 0 messages (at most the old lifetime). From the `rabbitmq` terminal:

   ```sh
   rabbitmqctl list_queues name messages
   ```

3. Once it shows 0, delete the queue, set `Waitlist__OfferTtl` on the `api` service, and start the API, which
   declares it again. The delete removes any message still inside, and RabbitMQ rejects `--if-empty` on a quorum
   queue (`measured` on 4.3.4), so step 2 is the only safeguard:

   ```sh
   rabbitmqctl delete_queue waitlist-offer-expiry
   ```

The root `docker-compose.yml` does not map `Waitlist__OfferTtl`, so add it there first.

## Phase 12: Kafka booking events and clinic metrics

Phase 12 adds a booking event log in Kafka, daily clinic metrics, and the migration `AddKafkaAnalyticsReadModels`. Design:
[ADR 015](decisions/015-kafka-cloudevents-json-and-replay.md). Both Compose files run one Kafka broker with the `kafka-data`
volume. They set the topic retention to no time limit and 1 GiB per partition. The API applies it only when it creates the
topic, so changing the setting later does not alter an existing topic.

Staging applies the migration on every deploy. In production, apply it by hand as described below.

### Migration

The migration adds `ClinicDailyMetrics` and `ProcessedKafkaEvents`, and replaces the pending index on `OutboxMessages`. The
index build is not concurrent, so it blocks outbox writes, and with them booking changes, until the migration commits.

1. Check the size first. With a few thousand rows the block should be brief (`inferred`):

   ```sql
   SELECT count(*) FROM "OutboxMessages";
   ```

2. Take a `pg_dump` backup, see
   [Backup and restore rehearsal](#backup-and-restore-rehearsal-postgresql-18).
3. Apply the migration by hand (see "Apply migrations").

The new image can book without the migration, because events use the existing outbox table (`inferred`). The analytics route fails with
`42P01` until it is applied, and `/health/ready` will not warn you. `Down` deletes the metrics and the processed event
ids. Only events that Kafka still holds can rebuild them.

### Turning Kafka on

`ConnectionStrings__kafka` (for example `kafka:9092`) is the only switch. Without it the API books normally and events wait in
`OutboxMessages`. They are sent once the setting is present. The API creates the topic `patientbooking.booking-events` with
three partitions. `/health/ready` never checks Kafka, so look at the backlog instead:

```sql
SELECT count(*), min("CreatedAtUtc") FROM "OutboxMessages"
WHERE "Transport" = 'Kafka' AND "DispatchedAtUtc" IS NULL;
```

The broker has no authentication, so never publish its port.

The same setting starts the wait alert for admins. `ClinicSla__Window` (default `00:15:00`) and `ClinicSla__MaxAverageWait`
(default `00:30:00`) change it, and the API refuses to start with a value out of range. The API hosts and the broker need
synchronized clocks.

### Rebuilding the metrics from offset 0

This works only while Kafka still holds every event since the first one, because expired events cannot be rebuilt from
Kafka alone. The replay was rehearsed in disposable containers with a topic that still held everything. The commands below
have not been run on a server. Totals are partial while it runs. Run the Kafka commands in the `kafka` container and the
SQL in the `postgres` container.

1. Stop every API instance, then confirm the group has no members:

   ```sh
   /opt/kafka/bin/kafka-consumer-groups.sh --bootstrap-server localhost:9092 --describe --group analytics-projector --members
   ```

2. Read the earliest and latest offset of each partition. **Stop here if any earliest offset is not 0**, because the missing
   events would be lost from the metrics:

   ```sh
   /opt/kafka/bin/kafka-get-offsets.sh --bootstrap-server localhost:9092 --topic patientbooking.booking-events --time earliest
   /opt/kafka/bin/kafka-get-offsets.sh --bootstrap-server localhost:9092 --topic patientbooking.booking-events --time latest
   ```

   Stop as well if the latest offsets add up to fewer than this count:

   ```sql
   SELECT count(*) FROM "ProcessedKafkaEvents" WHERE "ConsumerGroup" = 'analytics-projector';
   ```

   A sum that is high enough does not prove that nothing is missing, because duplicate records count too. Step 6 is the
   check that does. With an empty target database there is nothing to compare, so rely on the earliest offsets.

3. Back up both tables:

   ```sql
   CREATE TABLE "ClinicDailyMetricsBackup" AS TABLE "ClinicDailyMetrics";
   CREATE TABLE "ProcessedKafkaEventsBackup" AS
     SELECT * FROM "ProcessedKafkaEvents" WHERE "ConsumerGroup" = 'analytics-projector';
   ```

4. Reset the group. The stored event ids still block double counting, so stopping after this step changes nothing:

   ```sh
   /opt/kafka/bin/kafka-consumer-groups.sh --bootstrap-server localhost:9092 --group analytics-projector \
     --topic patientbooking.booking-events --reset-offsets --to-earliest --execute
   ```

5. Clear both tables in one transaction, then start the API:

   ```sql
   BEGIN;
   DELETE FROM "ClinicDailyMetrics";
   DELETE FROM "ProcessedKafkaEvents" WHERE "ConsumerGroup" = 'analytics-projector';
   COMMIT;
   ```

6. When `--describe --group analytics-projector` shows zero lag, this must return 0. Then drop the two backup tables:

   ```sql
   SELECT count(*) FROM "ProcessedKafkaEventsBackup" b
   WHERE NOT EXISTS (SELECT 1 FROM "ProcessedKafkaEvents" p
     WHERE p."ConsumerGroup" = b."ConsumerGroup" AND p."EventId" = b."EventId");
   ```

7. If it is not 0, stop the API, repeat step 4, restore both tables in one transaction, and start the API. The restored
   ids block the old events, and newer ones are counted:

   ```sql
   BEGIN;
   DELETE FROM "ClinicDailyMetrics";
   DELETE FROM "ProcessedKafkaEvents" WHERE "ConsumerGroup" = 'analytics-projector';
   INSERT INTO "ClinicDailyMetrics" SELECT * FROM "ClinicDailyMetricsBackup";
   INSERT INTO "ProcessedKafkaEvents" SELECT * FROM "ProcessedKafkaEventsBackup";
   COMMIT;
   ```

If the broker loses its storage, the events of the last 7 days are still in the outbox. Clearing their `DispatchedAtUtc` sends
them again with the same ids.

## Phase 13: ReadyToRun image and memory limits

Design: [ADR 016](decisions/016-conformance-r2r-and-k6-performance-baseline.md). There is no migration.

### What changes on the server

- The root `docker-compose.yml` (production) adds `mem_limit`: api 768m, postgres 768m, valkey 256m. Kafka already has
  1g. Expect Compose to recreate the `api`, `postgres` and `valkey` containers, with a brief restart (`inferred`).
- `rabbitmq` and `kafka` keep the same definition, so they should not be recreated (`inferred`). Still record the node
  name first, see [Check the node name before recreating `rabbitmq`](#check-the-node-name-before-recreating-rabbitmq).
- `docker-compose.staging.yml` has the same limits, so staging runs with them first.
- The API image uses ReadyToRun for `linux-x64`. It is about 539 MB, against about 585 MB for the previous `Dockerfile`
  image (`measured` on the dev PC). ReadyToRun adds size compared with a `linux-x64` build without it (482 MB), but the
  old image carried every `runtimes/` folder.

### What users notice

- Signed-in people stay signed in (`inferred`).
- A two-factor sign-in that was waiting for its code when the deploy happened must be started again. The pending token
  lives 5 minutes.
- Turning off 2FA needs `currentPassword`. `2fa/setup` answers 409 while 2FA is on.
- Google sign-in asks for the second factor when 2FA is on, and links an existing account only for a Gmail or Workspace
  address.

### How to check

On the VPS host:

```sh
docker stats --no-stream
docker inspect --format '{{.Name}} OOMKilled={{.State.OOMKilled}} limit={{.HostConfig.Memory}}' $(docker ps -aq)
```

`OOMKilled` should be `false`. `api`, `postgres` and `valkey` should show the new limits. In a
load run with these limits nothing was killed, and the highest peaks were api 292 MiB, postgres 353 and valkey 4.

### How to roll back

Set `API_IMAGE` back to the previous digest and redeploy. That also brings back the old behaviour of the auth routes. The
limits live in the Compose file, so an image rollback keeps them. To remove one, revert its `mem_limit` line in Git and
redeploy, which recreates that container again.

## Local Aspire AppHost versus what Dokploy deploys

`PatientBooking.AppHost` (Aspire 17) runs the stack on a developer machine only: `aspire start --apphost
PatientBooking.AppHost/PatientBooking.AppHost.csproj`. Dokploy never sees it. Dokploy runs the hand-written
root `docker-compose.yml`, which is the single deploy source
([ADR 008](decisions/008-aspire17-apphost-and-dokploy-compose.md) records why Aspire's
Compose publisher was probed and not adopted). Since Phase 3 it pulls a digest-pinned GHCR image instead of
building the root `Dockerfile` (see "Digest-pinned GHCR deploys and staging" below).

## Digest-pinned GHCR deploys and staging

[ADR 011](decisions/011-ghcr-digest-staging-and-prod-promotion.md) records the decisions. Claims below are
labeled `measured` (checked in this repo) or `inferred` (not run against a live Dokploy or VPS).

### How a deploy flows

1. A push to `master` runs CI. The `build` job pushes `ghcr.io/gramnaster/patientbooking-api:sha-<shortsha>` and
   `:latest`, then outputs the digest reference `ghcr.io/gramnaster/patientbooking-api@sha256:<digest>`.
2. `deploy-staging` runs `scripts/dokploy_deploy.py` with that reference. The script sets `API_IMAGE` in the
   staging compose application's Dokploy **Environment** via `POST /api/compose.saveEnvironment` (every other line is
   preserved, and the Member key needs no `canCreateServices` privilege), triggers the deploy, waits for the new
   deployment to finish, then smoke-tests `/health/live`, `/health/ready`, `/api/clinic`, and `/openapi/v1.json`. It
   prints the previous `API_IMAGE` first, which is the rollback value.
3. `deploy-production` is skipped until the repository variable `ENABLE_PROD_DEPLOY` is `true` (Stage 3B). It
   promotes the same digest staging just verified, behind the protected `production` environment.

Dokploy no longer builds the image. `docker-compose.yml` and `docker-compose.staging.yml` take
`image: ${API_IMAGE:?set API_IMAGE}` for `api` and `migrator`, so Compose fails fast if the variable is missing.
Run the migrator by hand with `docker compose --profile tools -f <compose-file> run --rm migrator` (there is no
`--build` any more).

### GHCR package visibility (measured)

`ghcr.io/gramnaster/patientbooking-api` is publicly pullable (anonymous `tags/list` and digest manifest pull return
HTTP 200), so Dokploy needs no `docker login` on the VPS. If you ever switch the package to **private**, run
`docker login ghcr.io -u <github-user>` once on the VPS host with a classic personal access token scoped only to
`read:packages` (never commit that token to the repo).

### Staging setup (one time)

1. In Dokploy, create a second **Compose** application from this repo that deploys `docker-compose.staging.yml`.
   Give it its own database credentials in its **Environment** editor (`POSTGRES_USER`, `POSTGRES_PASSWORD`,
   `RABBITMQ_USER`, `RABBITMQ_PASSWORD`, JWT and lookup-protection keys, `PUBLIC_BASE_URL`, and the other values
   production uses; never reuse production secrets). Set `API_HOST_PORT` and `RABBITMQ_MGMT_HOST_PORT` only if
   8081 or 15673 collide on the VPS. `API_IMAGE` is written by the deploy script.
2. Staging runs its migrator automatically: `migrator` has no profile and `api` waits for it with
   `service_completed_successfully`. Production keeps the manual `--migrate` step above, so promoting a digest that
   carries a migration to production needs that step too. Run it from the production `api` terminal right after the
   production deploy, or before it with the `tools`-profile migrator.
3. Apply the RabbitMQ policy once on the new broker, from the staging `rabbitmq` container terminal, because
   policies live in the broker's own volume and the staging volume starts empty. Use the exact
   `rabbitmqctl set_policy email-delivery-retry-limit ...` command in "Retry/dead-letter policy" below, then confirm
   it with `rabbitmqctl list_policies`.
4. The staging service is named `api-staging`, not `api`, because the service name is its DNS alias on the shared
   external `dokploy-network` (verified live on staging). Two services called `api` would let Traefik load-balance
   production traffic onto staging. In the staging application's **Domains** tab, target the service `api-staging` on
   port 8080, and confirm each domain reaches the right stack.
5. Turn off **Auto Deploy** and any deploy webhooks on both compose applications, so the script is the only thing
   that starts a deploy. The script reads the environment, edits one line, and writes it back, which is not atomic,
   so keep a single operator or workflow touching a stack's environment at a time.

### Rollback and what the smoke checks prove

- A retry after a failed run prints the failed digest as "previous API_IMAGE". Keep the last good digest from the
  earlier successful run's log, and set `API_IMAGE` back to that value to roll back.
- The smoke checks hit public URLs and cannot show which container answered, because the API has no version
  endpoint. A pass during a slow container swap can come from the old container. Confirm the running digest with
  `docker ps --format '{{.Image}}'` on the VPS when it matters.
- Known residuals (inferred, not fixed in Stage 3A): the workflow pins actions by tag instead of commit SHA, and the
  `build` job holds `packages: write` for pull-request runs too (the registry login is skipped on them).

### GitHub and Dokploy configuration

- Create a Dokploy user with the **Member** role and grant it only the staging compose service (add production in
  Stage 3B). Generate the API key from that user. An admin key must never be stored in GitHub.
- Store these as **environment secrets** on each GitHub environment (`staging`, later `production`):
  `DOKPLOY_URL` (`https://` origin), `DOKPLOY_API_KEY`, `DOKPLOY_COMPOSE_ID`. Set `DEPLOY_BASE_URL` (the public
  `https` origin of that stack) as an environment variable, or as a secret if you prefer.
- Add required reviewers to the `production` environment before setting `ENABLE_PROD_DEPLOY=true`.
- The key can read the compose environment through `compose.one`, which holds the application's secrets. Treat it
  like a secret store credential and rotate it if a workflow log or fork ever looks suspicious.

### Backup and restore rehearsal (PostgreSQL 18)

Take a backup before every production promotion that carries a migration, and rehearse the restore at least once
before relying on it. Run these on the VPS host over SSH. `<postgres-container>` comes from
`docker ps --filter "name=postgres"`. The commands read `POSTGRES_USER` from inside the container, so no password
appears in them.

```sh
# 1. Custom-format dump (compressed, restorable with pg_restore)
docker exec <postgres-container> sh -c 'pg_dump -U "$POSTGRES_USER" -d PatientBookingDb -Fc' > patientbooking-$(date -u +%Y%m%dT%H%M%SZ).dump

# 2. Prove the file is a readable archive and not empty
pg_restore --list patientbooking-<timestamp>.dump | head -20
```

If `pg_restore` is not installed on the host, pipe the same file into the container instead
(`docker exec -i <postgres-container> pg_restore --list < file.dump`).

```sh
# 3. Restore into a scratch database (never into PatientBookingDb)
docker exec <postgres-container> sh -c 'createdb -U "$POSTGRES_USER" PatientBookingScratch'
docker exec -i <postgres-container> sh -c 'pg_restore -U "$POSTGRES_USER" -d PatientBookingScratch --no-owner --exit-on-error' < patientbooking-<timestamp>.dump
```

Verify the tables and exact row counts match the source. `\gexec` runs one generated `count(*)` per table:

```sh
for db in PatientBookingDb PatientBookingScratch; do
  echo "== $db"
  docker exec -i <postgres-container> sh -c "psql -U \"\$POSTGRES_USER\" -d $db -At" <<'SQL'
SELECT format('SELECT %L AS table_name, count(*) FROM %I.%I', tablename, schemaname, tablename)
FROM pg_tables WHERE schemaname = 'public' ORDER BY tablename \gexec
SQL
done
```

The two listings must be identical, apart from rows written to the live database after the dump started. Then drop
the scratch database:

```sh
docker exec <postgres-container> sh -c 'dropdb -U "$POSTGRES_USER" PatientBookingScratch'
```

Two traps:

- **Back up the Data Protection key ring too.** Personal columns are encrypted with keys in the `api-keys` volume.
  A database dump restored without it is unreadable. Copy the volume with
  `docker run --rm -v <project>_api-keys:/keys:ro -v "$PWD":/backup alpine tar czf /backup/api-keys-<timestamp>.tgz -C /keys .`
  (`docker volume ls` shows the real volume name).
- **Dumps hold encrypted PII and the key ring unlocks it.** Store them off the VPS with restricted access and never
  commit them. The Compose `postgres` volume `postgres-data` is not a backup.

## RabbitMQ

Supply `RABBITMQ_USER` and `RABBITMQ_PASSWORD` in Dokploy's Compose **Environment** editor before
first deploy - Compose maps them straight to the broker's `RABBITMQ_DEFAULT_USER`/`RABBITMQ_DEFAULT_PASS`
and to the API's `RabbitMq__UserName`/`RabbitMq__Password`. AMQP (5672) has no host mapping, same as
PostgreSQL - the API reaches the broker over the internal Compose network by service name and never
needs a published port. The management UI (15672) is published loopback-only
(`127.0.0.1:15672:15672`) so it's reachable through an SSH tunnel but never from the public
interface - binding to `127.0.0.1` rather than `0.0.0.0` is what keeps it non-public even though a
port is technically published. For ad hoc inspection of queues, SSH-tunnel instead of opening the
port publicly:

```sh
ssh -L 15672:localhost:15672 <user>@<vps-host>
```

Then browse `http://localhost:15672` and sign in with a broker operator account that has
a management tag and the required vhost permissions. An untagged application account
cannot log into this UI, even when its API connection works. See
[management permissions](https://www.rabbitmq.com/docs/management#permissions).

### Check the node name before recreating `rabbitmq`

The `rabbitmq` service sets no `hostname:`, so Docker uses the container ID as the hostname, and RabbitMQ
derives its node name (`rabbit@<hostname>`) and its data directory from it. A recreated container gets a new
hostname, so the broker can start with an empty node while the old data stays in the `rabbitmq-data`
volume under the old node name. Before any step that recreates this container (a Compose change to the
service, `--force-recreate`, or a full redeploy that changes its definition), record the live name from the
**RabbitMQ container terminal**:

```sh
rabbitmqctl status | grep -i "^Node name"
ls /var/lib/rabbitmq/mnesia
```

After the redeploy, run the same two commands. If the node name changed, the queues, policies, and users
live under the old directory. Restore the old name for the new container (an explicit `hostname:` set to the
old value) rather than recreating the topology. The commands were run against the local dev broker, where `rabbitmqctl status` prints `Node name: rabbit@<container id>` and `mnesia` holds one directory per past container. This repo's root `docker-compose.yml` was not changed for this in Phase 7, and the check has not been run against the real VPS.

### Existing-broker account setup

Changing default-user environment variables does not update users in an existing broker volume.
If only `guest` exists, run these commands in Dokploy's **RabbitMQ container terminal**:

```sh
rabbitmqctl list_users
rabbitmqctl add_user patientbooking 'REPLACE_WITH_GENERATED_PASSWORD'
rabbitmqctl set_permissions -p / patientbooking ".*" ".*" ".*"
```

Use a long, randomly generated alphanumeric password to avoid shell quoting mistakes.
Run `add_user` only if that user is missing. This creates an application account without
management privileges, with configure/write/read access to all resources in `/`.

Set the matching values in Dokploy's Compose **Environment** editor:

```dotenv
RABBITMQ_USER=patientbooking
RABBITMQ_PASSWORD='REPLACE_WITH_THE_SAME_PASSWORD'
```

Save and redeploy. Check API logs for successful broker connectivity and verify a booking
notification. Account setup is one-time while `rabbitmq-data` persists; do not delete the
volume to fix credentials. Never paste the real password into committed documentation.
See [RabbitMQ user management](https://www.rabbitmq.com/docs/access-control#user-management).

The API starts and keeps serving bookings and patient registrations even if the broker is down or
not yet deployed - every kind of background email (booking confirmation, registration confirmation,
and any future kind) queues up in one shared database outbox (`EmailOutboxMessages`) and gets
delivered once the broker's reachable. Nothing needs the broker to be healthy before the API starts.

### One shared pipeline for every email kind

As of the 2026-09-10 consolidation, booking confirmation and patient-registration confirmation share
a single delivery pipeline instead of two separate ones: one outbox table
(`EmailOutboxMessages`), one dedup table (`SentEmailNotifications`), one queue (`email-delivery`),
one failed queue (`email-delivery.failed`), one dispatcher (`EmailOutboxDispatcher`), and one
consumer (`EmailDeliveryConsumer`). `BookingPlacement`/`RegisterHandler` each compose their own
Subject/HtmlBody before staging a row - the shared consumer never inspects what kind of email it's
sending, so adding another ordinary email type does not require another table, queue, dispatcher, or
consumer. See `docs/knowledge/rabbitmq-email-delivery.md` for the contributor walkthrough of
adding a new email type.

### Retry/dead-letter policy (one-time, per broker)

The `email-delivery` queue's redelivery limit and dead-letter routing are applied as a broker
**policy**, not as queue arguments - policies attach to an existing queue without redeclaring it,
so there's nothing to conflict with if the queue already exists. This only needs to be run once per
broker (it's stored with the broker's own metadata, alongside `rabbitmq-data`, and survives
restarts/redeploys); a fresh broker with an empty volume needs it run again. From the `rabbitmq`
container's terminal:

```sh
rabbitmqctl set_policy email-delivery-retry-limit "^email-delivery$" \
  '{"delivery-limit":3,"dead-letter-exchange":"email-delivery.dlx","dead-letter-routing-key":"email-delivery.failed","dead-letter-strategy":"at-least-once","overflow":"reject-publish"}' \
  --apply-to queues
```

`dead-letter-strategy: at-least-once` (quorum queues only) keeps a dead-lettered message in
`email-delivery` until the broker confirms `email-delivery.failed` actually accepted it,
retrying periodically if the failed queue is temporarily unreachable, instead of the default
`at-most-once` behavior where a message can be lost during the hand-off. This mode requires
`overflow: reject-publish` - the default `drop-head` overflow strategy silently defeats
`at-least-once` even without a queue length limit set - and the `stream_queue` feature flag, which
is enabled by default on a fresh `rabbitmq:4-management-alpine` broker (confirm with
`rabbitmqctl list_feature_flags | grep stream_queue` if in doubt). See
[quorum queue dead-lettering](https://www.rabbitmq.com/docs/quorum-queues#dead-lettering).

Consider also setting `max-length` or `max-length-bytes` in the same policy body if
`email-delivery.failed` is ever unreachable for an extended period - RabbitMQ recommends this to
bound how much `email-delivery` can retain while retrying delivery to it. Not set here; pick a
value against your actual message volume before adding it.

Verify with `rabbitmqctl list_policies`, or per-queue via `rabbitmqctl list_queues name policy` or
the management UI's queue detail page ("Effective policy definition"). To change an existing
broker's policy later, re-run `set_policy` with the same name and the new JSON body - it replaces
the definition in place; no queue redeclaration or restart is needed, and Compose's `--build`
redeploys never touch this since it lives in the broker's own persisted metadata, not the image.

Messages that exhaust their 3 delivery attempts, or that fail to deserialize at all, land in the
durable `email-delivery.failed` queue (declared automatically by the app, same as the main
queue) with full `x-death` history for diagnosis - see
[RabbitMQ's dead-lettering docs](https://www.rabbitmq.com/docs/dlx) and
[quorum queue delivery limits](https://www.rabbitmq.com/docs/quorum-queues#poison-message-handling).

### One-time migration cutover from the old per-domain pipelines (this deploy only)

> **Phase 8 note.** This runbook was written against SQL Server. The PostgreSQL cutover above starts from an empty
> database that never held the legacy `BookingOutboxMessages`/`RegistrationOutboxMessages` tables or the old queues'
> in-flight work, so the drain and migration-content steps apply only to a deployment still on the SQL Server
> schema. The commands below use PostgreSQL syntax and service names so they match the current Compose file.
>
> **Phase 3 note.** This cutover predates GHCR digest pinning. Dokploy no longer builds `api` or `migrator` from
> source, so wherever a step below says the image is built (step 7's "builds from whatever commit is checked
> out", and `run --build --rm migrator`), read it as: set `API_IMAGE` to the target digest first and drop
> `--build`. The procedure is historical and was not re-run.

This deploy replaces the previous two separate pipelines (`booking-confirmed` /
`registration-confirmation`, each with their own outbox and dedup table) with the single
`email-delivery` pipeline above. Booking and registration confirmation used to each run their own
consumer/dispatcher; this deploy retires both of those in favor of the shared ones. Because two
consumers cannot safely run against the same in-flight work, and because this is a solo, low-volume
application, the chosen transition is a **documented maintenance-window cutover**, not a
dual-running compatibility shim (rolling upgrade support would be meaningfully more complex than
this app's traffic justifies).

This is a one-time consolidation procedure, not the shape of a routine future deploy - a normal
code-only or schema-compatible release still just goes through Dokploy's **Deploy** button,
unmodified, per "For later code-only deployments" above. Steps 6-8 below still use that same
Deploy button (so Dokploy's own git-pull and Traefik-label generation keep running normally) but
temporarily swap its Compose **Advanced** tab **Custom Command** for one deploy, so the sequence
becomes old API stopped → new migration and broker policy applied → new API started, in that
exact order - something the button's own default command can't express for a Compose app, since
its default always starts every non-tool-profile service together (see step 7).

**Terminal labels used below:** **local PowerShell** (your own machine, outside the VPS),
**VPS SSH** (an SSH session on the VPS host itself, not inside any container), **RabbitMQ
terminal** / **PostgreSQL terminal** (Dokploy's container-terminal feature for the `rabbitmq` /
`postgres` service, then `psql -U "$POSTGRES_USER" -d PatientBookingDb`), **Dokploy UI** (the web panel for anything other than a container terminal).

**Placeholders, defined once:** `<domain>` is the API's public domain
(`api.industrialhinterlands.cloud` per the Compose file's network comment - confirm in Dokploy's
**Domains** tab). `<vps-host>` / `<vps-public-ip>` are the VPS's SSH hostname and public IP.
`<project-name>`, `<working_dir>`, `<compose-file>` come from "Locating the Dokploy project
directory" above. `<branch>` is whatever branch Dokploy's **General** tab shows configured for
this app - confirm it there; do not assume `master`. `<ext-if>` is the VPS's public network
interface name, from `ip route show default` (the `dev <name>` field) - **VPS SSH**, read-only.

**Step 0 - prerequisites, pinned revision, and rollback artifact (VPS SSH + Dokploy UI).**

Dokploy has no built-in way to deploy an exact commit SHA - it always deploys whatever is
currently at the tip of the configured branch
([confirmed open feature request, Dokploy#4147](https://github.com/Dokploy/dokploy/issues/4147)).
The only way to make "the reviewed commit" and "what Dokploy deploys" the same thing is to make
sure nothing else moves `<branch>` during this procedure:

1. Confirm the exact commit you intend to deploy is really at the tip of `<branch>` right now:
   *(local PowerShell)* `git ls-remote origin <branch>` - compare the printed SHA against the
   commit you reviewed. **Stop and reconcile if they differ.**
2. *(Dokploy UI)* Open this app's **General** tab and turn **Auto Deploy** off, noting that it
   was on (so you can restore it after step 9). This is a real, documented toggle - without it, a
   webhook-triggered deploy from any push to `<branch>` (including one from a CI job or a stray
   push during this window) could start `api` mid-cutover using whatever Custom Command is
   currently configured, out of sequence with steps 6-8 below.
3. *(VPS SSH)* Confirm no other app on this host shares the ports you're about to block:
   ```sh
   docker ps --format '{{.Names}}\t{{.Ports}}'
   ```
   Note every container publishing `80`, `443`, or `8080`. If only `dokploy-traefik` and this
   app's `api` container appear, blocking those ports affects only this app (and Dokploy's own
   panel, handled below). If another app's container also appears, step 1's domain/Traefik block
   affects it too - there is no per-domain firewall block, only per-port - state that to yourself
   before proceeding, since there's no way around it at this layer without a redeploy (which is
   exactly what step 1 exists to avoid).
4. **Capture the current, working image as a rollback artifact** *(VPS SSH)*, before anything is
   rebuilt - once step 8 rebuilds `api`, this exact image may no longer have any tag pointing to
   it, and the old *container* being merely `stop`ped (step 6) does not by itself preserve a
   rebuildable, taggable reference to it (see step 8's rollback note for why):
   ```sh
   docker inspect <api-container> --format '{{.Image}}'
   docker tag $(docker inspect <api-container> --format '{{.Image}}') patientbooking-api:pre-cutover-rollback
   ```
   Expected: the second command prints nothing on success. Verify with
   `docker images patientbooking-api:pre-cutover-rollback` - expect one row. This tag is a local
   safety net only, independent of whatever Dokploy or git does next; keep it until step 9's
   verification passes.
5. **Record the pre-cutover commit SHA** *(VPS SSH)*, the "old commit" the rollback section below
   points back at:
   ```sh
   cd <working_dir>
   git log -1 --oneline
   ```
   Write this SHA down somewhere outside the VPS (it's not a secret) - once step 7 advances the
   checkout, this is the only record of exactly what was running before.

**Step 1 - block incoming traffic, without touching the running container.** Two things ruled
out first, both confirmed against official documentation rather than assumed:

- Disabling the API's domain in Dokploy's **Domains** tab does **not** work here. Per
  [Dokploy's domain documentation](https://docs.dokploy.com/docs/core/domains), Docker Compose
  services (unlike single-image Applications) "must redeploy... for domain changes to take
  effect," because Compose "does not support hot reloading of domain configurations." A redeploy
  here would rebuild and recreate the `api` container - killing `BookingOutboxDispatcher`/
  `RegistrationOutboxDispatcher` and the old consumers before they finish draining (they run
  in-process inside the API, not as separate worker containers).
- A plain `ufw deny` on 80/443/8080 does **not** reliably work either, because Docker manages its
  own `iptables`/`ip6tables` rules for published ports and routes that traffic through the `nat`
  table and the `FORWARD` chain, ahead of - and bypassing - the `INPUT`/`OUTPUT` chains ufw
  controls. This is Docker's own documented behavior, not a misconfiguration:
  ["Docker routes container traffic in the `nat` table, which means that packets are diverted
  before it reaches the `INPUT` and `OUTPUT` chains that ufw uses."](https://docs.docker.com/engine/network/packet-filtering-firewalls/)
  Docker explicitly provides a different, documented hook for exactly this case: the
  `DOCKER-USER` chain, which is consulted *before* Docker's own forwarding rules and is never
  flushed by Docker itself. See
  [Docker's iptables documentation](https://docs.docker.com/engine/network/firewall-iptables/).

Before blocking, open the Dokploy panel through an SSH tunnel. Its public port 3000 has been
closed since 2026-12-22 by the Hostinger VPS firewall (hPanel > Security > Firewall), which accepts
TCP 80, 443, and the SSH port. The panel's domain goes through the same Traefik,
so it goes down along with `<domain>` when you block 443.

*(local PowerShell, keep it open for the whole window)*
```powershell
ssh -L 3000:127.0.0.1:3000 <ssh-host>
```
Then sign in at `http://localhost:3000`. **Verify this now, it's a prerequisite, not a
nice-to-have**, since steps 2, 3, 7, and step 0's Auto Deploy toggle all need continued Dokploy
panel access during the blocked window.

*(local PowerShell)* Record the baseline for both public entry points this app exposes - the
domain through Traefik, and the API's directly-published port 8080 (`docker-compose.yml`'s `api`
service publishes `8080:8080`):
```powershell
curl.exe -m 8 -s -o NUL -w "%{http_code}`n" https://<domain>/api/clinic
curl.exe -m 8 -s -o NUL -w "%{http_code}`n" http://<vps-public-ip>:8080/api/clinic
```
Expected before blocking: the first prints `200`. The second should already fail to connect - if
it instead prints `200`, that is a pre-existing public exposure independent of this cutover; add
a permanent block for it separately from this maintenance window.

*(VPS SSH)* Check whether this VPS has any public IPv6 exposure at all, so you know whether the
`ip6tables` step below is needed:
```sh
ip -6 addr show <ext-if>
sudo ip6tables -L DOCKER-USER 2>&1 | head -1
```
If the first prints no global (non-`fe80`) address, this host has no public IPv6 - skip the
`ip6tables` commands below entirely, there is nothing for them to block. If the second reports
"No chain/target/match by that name," Docker is not managing `ip6tables` on this host, and the
plain `ip6tables` commands below would need a different (host-level) approach - **stop and
reassess rather than guessing** if you have a global IPv6 address *and* no `DOCKER-USER` chain in
`ip6tables`.

*(VPS SSH)* Block all three public entry points at once, matched only on traffic arriving from
the external interface (loopback and Docker's internal bridge traffic are untouched, so SSH, the
health check in step 8, and the RabbitMQ SSH tunnel keep working):
```sh
sudo iptables  -I DOCKER-USER -i <ext-if> -p tcp --dport 80   -j DROP
sudo iptables  -I DOCKER-USER -i <ext-if> -p tcp --dport 443  -j DROP
sudo iptables  -I DOCKER-USER -i <ext-if> -p tcp --dport 8080 -j DROP
```
Only if the IPv6 check above found a global address and an existing `DOCKER-USER` chain:
```sh
sudo ip6tables -I DOCKER-USER -i <ext-if> -p tcp --dport 80   -j DROP
sudo ip6tables -I DOCKER-USER -i <ext-if> -p tcp --dport 443  -j DROP
sudo ip6tables -I DOCKER-USER -i <ext-if> -p tcp --dport 8080 -j DROP
```

*(local PowerShell)* Re-run both `curl.exe` commands above. **What "blocked" looks like:** a
timeout within the `-m 8` window (curl exit code `28`, `Operation timed out`) - the `DROP` target
silently discards the packet rather than returning an HTTP response, so there's no status code to
compare, only "no response arrived." A fast `curl: (7) Failed to connect` is also acceptable
evidence (something else on the path refused it outright); a `200`, or any other actual HTTP
response, is not. **Stop and investigate instead of proceeding to step 2 if either check still
returns a real HTTP response** - traffic is not actually blocked, and continuing risks a booking
or registration landing after you've started treating the outboxes as drained.

**Step 2 - drain the old outboxes.** *(PostgreSQL terminal)* They normally clear within seconds,
since `BookingOutboxDispatcher`/`RegistrationOutboxDispatcher` poll every 5s:
```sql
SELECT COUNT(*) FROM "BookingOutboxMessages" WHERE "DispatchedAtUtc" IS NULL;
SELECT COUNT(*) FROM "RegistrationOutboxMessages" WHERE "DispatchedAtUtc" IS NULL;
```
Expected: both `0`. **If either is non-zero, wait and recheck rather than proceeding** - do not
continue while a row could still be in flight, since nothing will dispatch it once step 6 stops
these dispatchers for good.

**Step 3 - confirm both old queues are actually empty, not just "ready" empty.** *(RabbitMQ
terminal, or the management UI via the SSH tunnel in the [RabbitMQ](#rabbitmq) section)* Check
both `messages_ready` **and** `messages_unacknowledged` for `booking-confirmed` and
`registration-confirmation`:
```sh
rabbitmqctl list_queues name messages_ready messages_unacknowledged
```
Expected: both columns `0` for both queue names. `messages_ready` alone can read 0 while a
message is still `messages_unacknowledged` - delivered to an old consumer but not yet acked -
which is not yet safe to treat as drained. **Stop and recheck rather than proceeding if either
column is non-zero for either queue.**

**Step 4 - resolve failed messages.** *(RabbitMQ management UI via the SSH tunnel)* If either old
**failed** queue (`booking-confirmed.failed` / `registration-confirmation.failed`) holds messages
you still intend to recover, replay them now using the same non-destructive procedure documented
under "Recovery from `email-delivery.failed` is manual" below (peek with requeue, republish to
the *old* main queue, confirm the old dedup table gained the row, only then remove the original) -
the old consumers must still be running for a replay to be processed at all. After step 6, nothing
consumes `booking-confirmed` or `registration-confirmation` any more, so a message republished to
either old queue after that point will never be delivered.

**Step 5 - repeat steps 2 and 3 once more, immediately before stopping the old API.** Replaying
failed messages in step 4 itself publishes to the old main queues, and any earlier check result is
already stale by the time you act on it. This second pass should show the exact same zeros as the
first. **Stop and do not proceed to step 6 if it doesn't** - something published or redelivered
between the two passes, and step 1's traffic block needs re-verifying before you go further.

**Step 6 - stop the old API.** *(VPS SSH)*, using the project identity from "Locating the Dokploy
project directory" above:
```sh
docker compose -p <project-name> --env-file .env -f <compose-file> stop api
docker compose -p <project-name> --env-file .env -f <compose-file> ps -a api
```
Expected: the second command shows state `exited` (`-a` is required here - `ps` without it can
omit stopped containers). Using `stop`, not `down` or `rm`, is deliberate - it ends the process
(so the dispatcher/consumer definitely stop, matching what steps 2-5 just confirmed is safe)
without touching `postgres`, `rabbitmq`, their networks, or volumes. **This alone is not the
rollback plan** - step 8 rebuilds the `api` service, and Compose recreating a service removes its
prior container as part of that (see step 8's rollback note); the real fallback is the image
tagged in step 0. **Do not proceed to step 7 until `ps -a` shows `exited`.**

**Step 7 - advance the checkout through Dokploy itself, then run the migration and broker policy
with no API process running.** This app builds its image from source on every deploy (the
Dockerfile, not a pulled registry image - see the Compose file's own top comment), and the
`migrator` service (`profiles: ["tools"]`, `depends_on: postgres` only - confirmed by reading
`docker-compose.yml`, so running it cannot start `api` as a side effect) builds from whatever
commit is currently checked out in `<working_dir>`.

Advancing that checkout must go through Dokploy's own deploy pipeline, **not** a manual
`git reset --hard` in `<working_dir>`: Dokploy injects the running `api` container's Traefik
routing labels into the compose spec it deploys, generated fresh on every deploy from the
Domains-tab configuration (see "Locating the Dokploy project directory" above). A manual
`git fetch`/`git reset --hard` only touches git and the working tree - it does not re-run
Dokploy's label-generation step, so the *next* time `api` is actually started (step 8), whatever
process starts it needs to be Dokploy's own pipeline again, or those labels never get written and
the domain silently stops routing to the new container. Dokploy's own **Deploy** button normally
starts every non-tool-profile service (`postgres`, `rabbitmq`, `api`) together, with no separate
action that fetches new code without starting `api` - but Dokploy's Compose **Advanced** tab
(from "Locating the Dokploy project directory" above) exposes a **Custom Command** override that
fully replaces the command Dokploy runs at the end of its normal deploy pipeline (git pull, build,
label generation still happen first), which is the documented, supported way to make one Deploy
action run the migrator instead of `up`:

*(Dokploy UI)* On this app's **Advanced** tab, enable **Custom Command** (or edit the existing
one - you recorded its prior state in step 0) and set it to:
```
compose -p <project-name> -f <compose-file> run --build --rm migrator
```
using the exact project name and compose file(s) from "Locating the Dokploy project directory"
above (repeat `-f` once per file if more than one was listed). Save, then trigger **Deploy**.

Expected in the deploy log: the normal git-pull/build steps, then the migrator's own log line
`Database migrations completed successfully.`, and no `api`/`postgres`/`rabbitmq` container
restart reported. **Stop here - do not proceed further - on any other outcome.** It is safe to
just fix the cause and trigger **Deploy** again: the migration only applies pending changes and
is documented as safe to re-run (see "The migration" below), and no API instance is running yet
for a partial state to affect.

*(VPS SSH)* Confirm the checkout actually advanced to the reviewed commit (this is a read-only
check on what Dokploy just did, not a step that changes anything):
```sh
cd <working_dir>
git log -1 --oneline
```
Expected: the commit containing `ConsolidateEmailDelivery`
(`PatientBooking.Api.Domain/Migrations/20260910135147_ConsolidateEmailDelivery.cs` should now
exist under `<working_dir>`) - the same SHA confirmed against `<branch>`'s tip in step 0. **Not
verified against the actual VPS** - confirm `<working_dir>` really is a git checkout (it should
be; Dokploy clones the repo there) before relying on this.

*(RabbitMQ terminal)* Apply the shared policy from the [RabbitMQ](#rabbitmq) section above
(`email-delivery-retry-limit`), then confirm it:
```sh
rabbitmqctl list_policies
```
Expected: one row named `email-delivery-retry-limit` whose body matches that section exactly.
**Stop before step 8 if it doesn't match** - starting the new API against an unpolicied
`email-delivery` queue means a burst of retries has no delivery limit or dead-letter route yet.

**Step 8 - start the matching new API through Dokploy, then check it before restoring traffic.**
*(Dokploy UI)* On the same **Advanced** tab, restore the Custom Command to whatever you recorded
in step 0 (turn the toggle back off if it was off before; Dokploy's own built-in default is the
normal `up -d --build` equivalent, and going through it again is what re-runs label generation for
`api`). Trigger **Deploy**.

Expected in the deploy log: the normal git-pull/build steps (same commit as step 7 - nothing
should have moved `<branch>` since step 0 disabled Auto Deploy), then `api` reported as started.
*(VPS SSH)*:
```sh
docker compose -p <project-name> --env-file .env -f <compose-file> logs --tail 100 api
```
Expected: normal Serilog startup lines, no unhandled exception, and (if `ADMIN_SEED_EMAIL` is
configured) the existing admin-bootstrap line, not a new error. Then, still over SSH - this
reaches the container over the VPS's own loopback interface, which the `DOCKER-USER` rules from
step 1 never touch (they match only `-i <ext-if>`, not loopback), so it exercises the real API
without yet exposing it publicly:
```sh
curl -m 8 -s -o /dev/null -w '%{http_code}\n' http://localhost:8080/api/clinic
```
Expected: `200`. **Stop and do not restore traffic if this fails or the logs show exceptions** -
go to "Rollback" below instead of guessing at a fix live.

### Rollback

Three different points in this procedure need different responses - treat them differently
rather than reaching for one blanket rollback:

**Failure in step 7 (migration itself fails), before `api` starts at all.** No user-facing state
changed. Fix the cause and trigger Deploy again with the same Custom Command - the migration is
documented as safe to re-run (see "The migration" below).

**Failure in step 8 (new `api` fails its health check or logs exceptions), before traffic is
restored.** No real request has been served by the new code yet - this is a clean rollback.
`docker compose ... stop api` no longer gets you back to working code: Compose's own recreate
behavior for `up --build` removes the *previous* container for a service once the replacement is
running - [confirmed against Compose's `up` reference](https://docs.docker.com/reference/cli/docker/compose/up/) -
so the container `stop`ped in step 6 does not exist anymore for `docker compose start api` to
restart, even though that container object still existed when step 6 ran. Use the image tagged in
step 0 instead:
1. *(VPS SSH)* `docker compose -p <project-name> --env-file .env -f <compose-file> stop api`
2. Point Dokploy's source at the old commit: push a disposable ref at the pre-cutover SHA you
   recorded in step 0 (`git push origin <old-commit-sha>:refs/heads/rollback-pre-cutover`
   *(local PowerShell)*), then set that as the branch in this app's Dokploy **General** tab
   temporarily, and confirm the Custom Command override from the Advanced tab is off (using
   Dokploy's normal deploy path, not the migrator-only override).
3. Trigger **Deploy**. This rebuilds and starts `api` from the old, known-good commit through
   Dokploy's own pipeline - preserving the Traefik labels the same way any normal deploy does,
   which a hand-rolled `docker run` reconstructing env vars/volumes/networks/labels by hand would
   risk getting subtly wrong.
4. Restore the branch field to `<branch>` once resolved. The `patientbooking-api:pre-cutover-rollback`
   tag from step 0 is a faster, riskier alternative only if you're confident you can reconstruct
   every env var, volume mount, network attachment, and label the running container needs by hand -
   prefer the Dokploy redeploy above unless speed is critical.

The migration adds tables without touching the old ones, so the schema itself tolerates the old
code running against it - do not purge queues, drop the new tables, or roll the migration back to
do this rollback.

**Failure discovered after step 9 restores traffic and the new API has already accepted real
work.** This is not a clean rollback, and rolling back here has a real cost: only the *new* code
(`EmailOutboxDispatcher`/`EmailDeliveryConsumer`) reads `EmailOutboxMessages` - the old, retired
dispatchers never did and won't be restored. Rolling back to the old commit does **not** delete
any booking/registration confirmation queued during the new API's uptime (the additive migration
keeps the table), but it does **pause** delivery of anything queued during that window until the
new code is running again - nothing will dispatch those rows while the old code is active. Prefer
fixing forward (diagnose the new API's actual problem and redeploy the same new commit again)
over rolling back once real traffic has been accepted, specifically because rolling back doesn't
undo the problem for already-queued rows, it just delays them further. If the new API must come
down urgently regardless, use the same three-step rollback above, then treat draining
`EmailOutboxMessages` rows created during the new API's window as the first thing to check once
the new code is back - they resume automatically once `EmailOutboxDispatcher` is running again, no
manual replay needed for that class of row.

**Step 9 - restore traffic and verify a real email.** *(VPS SSH)*, reversing exactly the rules
step 1 added:
```sh
sudo iptables  -D DOCKER-USER -i <ext-if> -p tcp --dport 80   -j DROP
sudo iptables  -D DOCKER-USER -i <ext-if> -p tcp --dport 443  -j DROP
sudo iptables  -D DOCKER-USER -i <ext-if> -p tcp --dport 8080 -j DROP
```
Only if step 1 also applied the `ip6tables` versions:
```sh
sudo ip6tables -D DOCKER-USER -i <ext-if> -p tcp --dport 80   -j DROP
sudo ip6tables -D DOCKER-USER -i <ext-if> -p tcp --dport 443  -j DROP
sudo ip6tables -D DOCKER-USER -i <ext-if> -p tcp --dport 8080 -j DROP
```
*(Dokploy UI)* Turn **Auto Deploy** back on for this app (step 0 turned it off).

*(local PowerShell)* Re-run the two `curl.exe` checks from step 1. Expected: the domain check
prints `200` again; the 8080 check still fails to connect unless step 1 found it already open,
in which case block it permanently as its own follow-up, separate from this maintenance window.

Create one real booking and one real patient registration through the live API and confirm both
confirmation emails actually arrive at a real inbox within a few minutes - a clean migration and
a correct policy are necessary but not sufficient, and this is the only check that proves the
whole pipeline end to end. If either does not arrive, check `SentEmailNotifications` *(PostgreSQL
terminal: `SELECT * FROM "SentEmailNotifications" ORDER BY "SentAtUtc" DESC LIMIT 5;`)* and the
`email-delivery`/`email-delivery.failed` queues in the RabbitMQ management UI before assuming the
whole cutover failed - a single delivery hiccup doesn't necessarily mean the pipeline is broken.

**The migration** (`dotnet PatientBooking.Api.dll --migrate`, applied in step 7):

- Creates `EmailOutboxMessages` and `SentEmailNotifications`.
- Copies every row from `SentBookingNotifications` and `SentRegistrationNotifications` into
  `SentEmailNotifications` (matched by `Id`, safe to re-run) - so a legacy notification ID that
  somehow gets replayed later is still recognized as already-sent and skipped, not resent. Verified
  locally against populated old tables (including an `Id` present in both old dedup tables at once),
  not just an empty schema - see `EmailDeliveryMigrationCompatibilityTests` in
  `PatientBooking.Api.Tests`.
- Does **not** drop `BookingOutboxMessages`, `RegistrationOutboxMessages`,
  `SentBookingNotifications`, or `SentRegistrationNotifications`. They are retained as an inert
  historical/audit record - nothing in the codebase reads or writes them after this migration. This
  is deliberate: even if the preflight checks above are skipped, no data is silently destroyed. A
  future migration may drop these four tables once you have confirmed on the actual deployment
  target that they are empty and no longer needed for audit - that is a follow-up you choose to make,
  not something this migration does automatically.

The old `booking-confirmed-retry-limit` / `registration-confirmation-retry-limit` broker policies can
be left in place harmlessly after step 7 (they apply to queues nothing publishes to any more) or
removed with `rabbitmqctl clear_policy`; neither is required for the new pipeline to work.

### Recovery from `email-delivery.failed` is manual, not automatic

If PostgreSQL stays unavailable long enough for a delivery to exhaust its 3 attempts (each retry
waits 1 second plus reject/redeliver latency, so this takes on the order of seconds, not minutes),
the confirmation lands in the failed queue even though the underlying cause was transient and would
have succeeded on a later retry. Nothing consumes the failed queue - `Program.cs` registers two
hosted services for email delivery, `EmailDeliveryConsumer` (reads `email-delivery` only) and
`EmailOutboxDispatcher` - so a message that lands in `email-delivery.failed` stays there until
someone replays it by hand.

The procedure below never removes a message from `email-delivery.failed` until its replay is
confirmed to have worked. Get Message(s) with Ack Mode "Nack message requeue false" deletes on read
- using that as the first step, before you know the republish succeeded, means a failed republish
loses the message for good. Never use the queue's **Purge Messages** action for this: it discards
every message in the queue with no replay at all.

To replay a message once the underlying problem (PostgreSQL, SMTP, etc.) is fixed, from the
management UI (`http://localhost:15672` through the SSH tunnel above):

1. Open the `email-delivery.failed` queue's page and use **Get Message(s)** with **Ack Mode**
   set to "Nack message requeue true" - a non-destructive peek. The payload is shown and the
   message is immediately put back on the queue, so nothing is lost if you stop here.
2. Copy the **Payload** value exactly, and separately note its `notificationId` field. That field
   is the exact value `HandleDeliveryAsync` writes as `SentEmailNotifications.Id`, so it is what
   step 4 checks for and what step 5 uses to identify the message safely.
3. Open the `email-delivery` queue's page and use **Publish message**, leaving **Exchange**
   blank (the default exchange) and setting **Routing key** to `email-delivery`, then paste the
   unmodified payload back in and publish.
4. Confirm the republish actually worked before touching the failed queue: poll
   `SentEmailNotifications` for a row whose `Id` equals the `notificationId` from step 2 (or
   confirm the email itself arrived). Do not proceed to step 5 on a hunch - until that row appears,
   the message is still safe in `email-delivery.failed` precisely because you haven't removed it.
5. Only now remove the original. Use **Get Message(s)** with Ack Mode "Nack message requeue true"
   once more to confirm the message currently at the head of the queue is still the one whose
   `notificationId` you just confirmed processed - a different failure may have arrived at the head
   in the meantime. If it matches, repeat **Get Message(s)**, this time with Ack Mode "Nack message
   requeue false", to remove just that one message. If it doesn't match, leave it alone and handle
   whichever message actually failed on its own turn instead of removing the wrong one.

This is a manual, one-message-at-a-time procedure appropriate for this project's volume - it does
not use the Shovel plugin or `rabbitmqadmin` scripting, since neither is otherwise part of this
deployment. Redelivering through the same dedup path is safe even if the original send actually did
go through before failing later in the pipeline: `HandleDeliveryAsync`'s `SentEmailNotifications`
check skips sending again, so a message that turns out to already be a duplicate produces no second
email even after being replayed.
