---
name: checkpoint
description: Mid-session save point that commits the current work and writes a short handoff note.
disable-model-invocation: true
---

# Checkpoint

Bank the known-good state in two moves and keep working: a descriptive commit, then a short
`.claude/handoff.md`. For the end-of-session ritual with learning extraction, use `/wrap-up`.

## Steps

1. **Assess.** `git status --short` and `git diff --stat`. If the build or tests are red,
   say so in the note and ask JP whether to commit anyway.
2. **Stage by name.** Stage the specific files of this unit of work. Leave out `bin/`, `obj/`,
   `TestResults/`, `.vs/`, `.env*`, `secrets/`, and `.claude/settings.local.json`.
3. **Commit.** A new commit (never an amend) with a conventional prefix (`feat:`, `fix:`,
   `refactor:`, `test:`, `docs:`, `chore:`) and a body that says why. Hooks run. With nothing
   to commit, skip to the note.
4. **Write the note.** Overwrite `.claude/handoff.md` in the `/wrap-up` format, abbreviated:
   Completed, Pending (each with a file path and a concrete next step), Learned (only if
   something non-obvious surfaced), Context (branch and commit hash).
5. **Confirm.** Report the hash and the note's Pending list, then resume.

The checkpoint stays local: no push, no remote branches. Pushing `master` waits for JP's
approval of the exact command.

## Example

```
Commit 3f2a91c "feat: add booking cancellation window"
  PatientBooking.Api.Application/Features/Bookings/CancelBooking/CancelBookingHandler.cs
  PatientBooking.Api/Features/Bookings/CancelBookingEndpoint.cs
  PatientBooking.Api.Tests/BookingCancellationEndpointTests.cs

Handoff (.claude/handoff.md)
  Pending: ownership check on GET /api/Booking/{id} (GetBookingEndpoint.cs), then the
  cross-patient 404 test.
  Context: feature/booking-cancellation at 3f2a91c
```
