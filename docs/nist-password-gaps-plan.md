# Plan: close the NIST SP 800-63B-4 password gaps

Status: planned, not started (2026-12-24). Separate from Phases 12 and 13, and done before Phase 12.
Standard: [NIST SP 800-63B-4](https://pages.nist.gov/800-63-4/sp800-63b.html), sections 3.1.1.2 and 3.2.2.

## Scope

| Gap | Level | Fix |
|---|---|---|
| No cap on consecutive failed attempts | SHALL | 100 per authenticator, then disable it |
| Account deletion checks the password with no limit | SHALL | Same counted check |
| Breach check skips on outage | SHALL | Bundled local list that always runs |
| Admin seed skips the breach check | SHALL | Same checks as other password setters |
| No context-specific blocklist | SHALL compare; contents are examples | Whole-password match on email, names, service name |
| No NFC normalization | SHOULD | Normalize before hashing |

The 15-character minimum and the no-composition-rules policy already comply.

**Out of scope:** forced MFA for admins or employees, pepper, a higher PBKDF2 iteration count, new per-route throttling, a change-password endpoint.

**Deferred gaps and why:**

- Pepper (SHOULD): losing the key or rolling back the image would break sign-in, and a key on the same VPS adds little.
- Iteration count: old and new hashes would take different times, which can reveal which accounts exist, and hashing CPU would roughly double.

## Decisions

- **Outage behavior:** fall back to the local list. Failing closed would block password reset, which is the way back in after the cap.
- **Separate counters** for password, TOTP and recovery codes. A correct password must not erase TOTP failures.
- **Counters live in their own table.** Identity saves the whole user row, so a column on `ApplicationUser` could be overwritten with a stale value.
- **Reserve the attempt before verifying.** Otherwise parallel requests all pass a check at 99.
- **The existing lockout stays** (5 failures, 5 minutes). Every sign-in refusal stays `auth.invalid-credentials`.
- **Accepted risk:** someone who knows an email address can use up 100 attempts and force a reset. Passkey, Google and reset remain.

## Tasks

Run in order, one Sonnet coder at a time. Each coder runs build, format and focused tests only. One Haiku (`low`) run does the full gate after review fixes. Workers do not spawn agents.

### 1. Map the callers (Sonnet `medium`)

- List every password, TOTP and recovery-code verification, every password setter, and every read or write of `LockoutEnd`.
- Confirm whether the unconfirmed-email branch in `LoginHandler` verifies the password first.
- Confirm that passkey, Google and reset all refuse deleted accounts.

### 2. Attempt cap (Sonnet `high`)

- New table keyed by `(UserId, Authenticator)` with `Count`, cascading on user deletion. One EF migration.
- Reserve with one statement: `INSERT ... ON CONFLICT DO UPDATE SET Count = Count + 1 WHERE Count < 100 RETURNING Count`. Qualify column names. No row back means refuse.
- Commit the reservation outside any transaction a failed login rolls back.
- Order: deleted or locked check, reserve, verify. On success delete only that authenticator's row. On failure keep the existing `AccessFailedAsync` call.
- A correct password on an unconfirmed email does not count against the cap.
- A capped attempt must not call `AccessFailedAsync`, or an attacker could extend the temporary lockout. It still does equivalent hash work.
- When attempt 100 fails, send one email. A mail failure must not change the response.
- Passkey assertions need no counter.

### 3. Apply it and add recovery (Sonnet `high`)

- Use the counted check in login, passkey registration options, `DeleteAccountHandler`, 2FA login and anything else from task 1. Keep current deletion behavior for accounts with no password.
- Password reset clears the password counter and any temporary lockout. It never changes `LockoutEnd` when `DeletedAtUtc` is set or the value is `MaxValue`, and never clears TOTP or recovery-code counters.
- TOTP re-enrollment clears the TOTP counter. New recovery codes clear theirs.
- Document an operator procedure for a user with no sign-in method left.

### 4. Blocklist (Sonnet `medium`)

- Put a bundled common-password and dictionary list inside the existing breach checker. Record its source and license.
- Treat Polly's `BrokenCircuitException` and `TimeoutRejectedException` as outages (confirm the current catches miss them). Let caller cancellation propagate.
- One whole-password, case-insensitive check against email, local part, first name, last name, full name and service name. A longer password that merely contains one is allowed.
- Run it through `IPasswordValidator<ApplicationUser>`, so reset only reaches it after the token is validated. Registration also runs it on the request fields before looking up the account.
- The admin bootstrapper runs all checks, only when it sets a password.

### 5. NFC (Sonnet `medium`)

- Subclass `PasswordHasher<ApplicationUser>` and hash the NFC form. Verify NFC first, then raw input only if it differs, returning `SuccessRehashNeeded` on a raw match.
- The login dummy hash uses the same hasher. The blocklist checks the NFC form.
- Reject malformed Unicode without a 500.

### 6. Docs (Sonnet `low`)

Cover the deferred items, the accepted risk, recovery and rollback. An old image ignores the new table, so leave it in place. After a rollback, users with non-NFC passwords may need a reset.

## Acceptance checks (Haiku, against PostgreSQL)

1. Every caller from task 1 uses the counted check or has a stated reason not to.
2. With the temporary lockout controlled, attempt 100 is verified and attempt 101 is refused even with the right password.
3. From 99, 20 parallel wrong guesses give exactly one verification and one email.
4. Saving a stale tracked user through `UserManager.UpdateAsync` leaves counters unchanged.
5. A correct password, and a password reset, both leave TOTP failures intact. 2FA is still required after reset.
6. At the password cap, passkey and Google still work once any temporary lockout ends. More password attempts do not extend `LockoutEnd`.
7. Reset restores a capped account. Deleted accounts stay blocked through password, reset, passkey and Google.
8. Wrong passwords on account deletion count and trigger the temporary lockout.
9. With the breach service timing out, erroring or circuit-open, all four setters reject a listed password and accept an unlisted one.
10. Exact name or email matches are rejected and longer passwords containing them accepted. Reset with a bad token answers the same for known and unknown accounts.
11. Composed and decomposed forms both sign in, and old hashes still verify. Run in the deployed container image.
12. The migration applies to a copy of the current schema, and the previous image still signs in afterward.
13. The full "Done means" gate in `AGENTS.md` passes.

## Review and delivery

- This is auth and schema work, so the diff needs the project's `critical` review panel before commit or push.
- The plan itself was reviewed by Astra and judged by Opus. Neon did not run (out of weekly quota until 2026-12-27), so the gate records the panel as incomplete.
- Deploying needs a backup and a manual production migration, approved by the owner.
- The reworded breach message in `PasswordPolicy.cs` is still uncommitted and ships with this work.
