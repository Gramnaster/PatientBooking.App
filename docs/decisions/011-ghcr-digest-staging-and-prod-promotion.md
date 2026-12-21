# ADR-011: GHCR Digest Pinning, Auto-Migrating Staging, and Scoped Dokploy Promotion

## Status

Accepted (Stage 3A: image publishing, staging stack, and deploy script. Production promotion stays disabled until Stage 3B.)

## Context

1. Dokploy built the root `Dockerfile` from whatever sat at the tip of the configured branch. It cannot deploy an exact commit ([Dokploy#4147](https://github.com/Dokploy/dokploy/issues/4147)), so "the commit CI tested" and "the commit that shipped" could differ, and a deploy always cost a full image build on the VPS.
2. The hand-written root `docker-compose.yml` is the only deploy source ([ADR 008](008-aspire17-apphost-and-dokploy-compose.md)). Production migrations stay manual (`--migrate`), so a staging environment that deploys on every merge needs a different migration policy than production.
3. Both Compose projects publish ports on the same VPS. `api` was bound to `0.0.0.0:8080` and RabbitMQ management to `127.0.0.1:15672`, so a second stack would collide on both ports.
4. Dokploy's REST API authenticates with an `x-api-key` header. Any key that can read `compose.one` can read that compose application's environment, which holds the database, RabbitMQ, JWT, and protection-key secrets.

## Decision

1. **Publish immutable images to GHCR.** A push to `master` builds the image once and pushes `ghcr.io/gramnaster/patientbooking-api:sha-<shortsha>` and `:latest`. The workflow exports the digest reference `ghcr.io/gramnaster/patientbooking-api@sha256:<digest>` as `outputs.image_ref`. Pull requests build with `push: false`.
2. **Deploy only by digest.** Root `docker-compose.yml` and `docker-compose.staging.yml` use `image: ${API_IMAGE:?set API_IMAGE}` for `api` and `migrator`. `scripts/dokploy_deploy.py` accepts only `ghcr.io/gramnaster/patientbooking-api@sha256:<64 lowercase hex>`, so a moving tag can never be deployed.
3. **Separate staging Compose file.** `docker-compose.staging.yml` mirrors production but runs `migrator` without a profile and gates `api` on `depends_on.migrator: service_completed_successfully`. Staging therefore migrates automatically, inside Compose, before the API starts. `Program.cs` is unchanged: `--migrate` stays an explicit CLI mode and production keeps `migrator` under `profiles: ["tools"]`.
4. **Loopback ports from variables.** `api` publishes `127.0.0.1:${API_HOST_PORT:-8080}:8080` and RabbitMQ management publishes `127.0.0.1:${RABBITMQ_MGMT_HOST_PORT:-15672}:15672`. Staging defaults to 8081 and 15673. Traefik reaches `api` over `dokploy-network`, so the loopback bind loses nothing and Kestrel is no longer reachable on the public interface.
5. **Deploy through Dokploy's API, with a hardened script.** `scripts/dokploy_deploy.py` (stdlib only) reads the key from an environment variable, requires `https`, never follows redirects, never prints response bodies, the environment, or the key, refuses to write an empty or `POSTGRES_USER=`-less environment, updates `env` via `POST /api/compose.saveEnvironment` (requiring only `envVars: ["write"]`, not `service: ["create"]`), verifies the write by reading it back (restoring the original on mismatch), triggers the deploy, polls until the new deployment is `done`, then probes `/health/live`, `/health/ready`, `/api/clinic`, and `/openapi/v1.json` (`openapi` starting `3.2`).
6. **Promote the same digest.** `deploy-staging` runs automatically after `build` on `master`. `deploy-production` needs `build` and `deploy-staging`, requires `vars.ENABLE_PROD_DEPLOY == 'true'` and a protected `production` environment, and reuses the exact `image_ref` staging verified. It is skipped until Stage 3B.
7. **Scope the Dokploy API key.** Create a dedicated Dokploy user with the Member role, grant it only the staging (and later production) compose services, generate its key there, and store it only as a GitHub environment secret per environment. Never reuse an admin key.

## Consequences

### Positive

- The artifact that passed CI is the artifact that runs. Rollback is "set `API_IMAGE` to the previous digest" (the script prints the previous value before changing it).
- The VPS no longer builds images, so deploys are faster and the build toolchain is not needed on it.
- Staging exercises the real migration path on every merge, and a failed migration stops the API from starting against a stale schema.
- Neither Kestrel nor the RabbitMQ management UI is publicly reachable.

### Negative

- The Dokploy key can read compose secrets through `compose.one`, so a leaked key is a secret leak, not only a deploy risk.
- Production still needs a manual `--migrate` step before or after promoting a digest that carries a migration, so promotion is not fully automatic.
- The Dokploy API routes (`compose.one`, `compose.saveEnvironment`, `compose.deploy`, `deployment.allByCompose`) and deployment fields (`deploymentId`, `status`, `createdAt`) were verified against Dokploy `v0.31.13` source; future major Dokploy upgrades could still change them.
- A private GHCR package needs `docker login ghcr.io` on the VPS (classic PAT with `read:packages`), or the package must be public.
- The staging service is named `api-staging` so it does not share the `api` DNS alias with production on `dokploy-network`. Dokploy's Domains tab for staging must target `api-staging`.
- The environment read-modify-write is not atomic, and the smoke checks cannot prove which container answered. Auto Deploy stays off and one operator touches a stack at a time.

### Mitigations

- Key scoping (decision 7), environment-scoped secrets, required reviewers on `production`, and a script that logs status codes and exception class names only.
- `scripts/test_dokploy_deploy.py` covers secret preservation, fail-closed environment handling, digest and URL rejection, polling, smoke checks, redirects, and key leakage against a mock server.
- `docs/deployment.md` documents the GHCR login, the one-time RabbitMQ `email-delivery-retry-limit` policy for staging, the `api-staging` naming, rollback caveats, and a `pg_dump -Fc` backup and restore rehearsal.
