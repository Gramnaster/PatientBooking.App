---
name: wrap-up
description: End-of-session handoff into .claude/handoff.md, and the session-start loader (/wrap-up start).
disable-model-invocation: true
---

# Wrap-up

Sessions end, the repository remembers. At the end of a session, capture what was done, what
is pending, and what was learned. At the start of the next one (`/wrap-up start`), load it back.
For a mid-session save, use `/checkpoint`.

## Session end

1. **Review.** From `git status`, `git diff --stat`, and the conversation: files touched,
   tasks finished and unfinished, decisions and their reasons, corrections JP made.
2. **Uncommitted work.** If any exists, offer a commit (the `/checkpoint` steps) before
   writing the note.
3. **Write `.claude/handoff.md`** in the format below. One file, always overwritten. If it
   holds pending work from another session, ask JP whether to merge, overwrite, or skip.
4. **Extract learnings.** A correction or non-obvious fact that should outlive the session
   goes into `MEMORY.md` through the global `instinct-system` skill, as a one-line index entry
   with proof (`file:line` or a commit). The handoff's Learned section is the trigger, not
   the destination.
5. **Confirm.** Summarize the handoff and the memory entries for JP.

## Handoff format

Write it for a stranger: paths, reasons, next steps concrete enough to start without asking.

```markdown
# Session handoff

> Written: 2026-12-05 | Branch: feature/booking-cancellation

## Completed
- [x] Booking cancellation window (PatientBooking.Api.Application/Services/BookingServices.cs)

## Pending
- [ ] Ownership check on GET /api/Booking/{id}, following the patient scoping in
      PatientBooking.Api.Application/Services/BookingServices.cs
- [ ] Cross-user test: a non-member gets 404

## Learned
- The Testcontainers fixture needs Docker Desktop running before `dotnet test`

## Context
- Last commit: 3f2a91c "feat: add booking cancellation window" | Uncommitted: no
```

A good learning is specific and checkable ("`dotnet format` reports RCS1139 that the build
does not"). "Worked on bookings" is not a learning.

## Session start (`/wrap-up start`)

1. Read `.claude/handoff.md`, `MEMORY.md`, and `.claude/instincts.md` if present. A missing
   file is fine: note it and start clean.
2. Confirm `PatientBooking.App.slnx` is at the repo root and the Roslyn MCP server has
   loaded it (`get_workspace_status`).
3. Present the last session's work, the pending list, and the branch. Ask JP what to work on.
   Pending work waits for JP's pick.
