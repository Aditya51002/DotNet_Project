# MindCare Universal Worker Agent — Phase H6 Security Verification

**Date:** 2026-12-01

---

## 1. Service-to-Service & Identity Security
- `X-MindCare-Service-Token` is never exposed to browser JavaScript; checked in constant time (`CryptographicOperations.FixedTimeEquals` in ASP.NET, `hmac.compare_digest` in Python).
- Both H3 (`WorkerCapabilitiesController`) and H4 (`WorkerActionsController`) reject missing/invalid tokens, missing `sessionId`, ended/revoked `VoiceSession`s, sessions older than 2 hours, and deleted users.
- Roles (`Parent` / `Child`) and `ChildProfileId` ownership are always resolved server-side.

## 2. Navigation & Open-Redirect Protection (F-01 Fixed)
- `WorkerRuntimeService`, `WorkerBuddyController` (role-specific allowlists), and `floating-buddy.js` (`APPROVED_NAV_ROUTES`) reject protocol-relative (`//evil.com`), backslash (`/\`), scheme (`https:`), and cross-role routes.

## 3. Page Context & Privacy Boundaries
- `page-context.js` and `WorkerBuddyController.SanitizePageContext` exclude hidden inputs, passwords, CSRF tokens, secrets, and `journal` fields on Parent pages.
- `journal.submit` never echoes raw journal text; Parent handlers (`insights.get_weekly`, `insights.get_daily_summary`, `reports.get_latest`, `parent.get_child_summary`) return only parent-safe summaries and counts.

## 4. Confirmation & Idempotency
- Confirmation tokens (`WorkerActionConfirmations`) bind `(UserId, CapabilityId, TaskId, StepId, InputHash, ExpiresAt)` and transition `Approved -> Consumed` atomically; only cookie-authenticated users (`POST /api/worker/actions/confirm`) can approve.
- Idempotency (`WorkerActionExecutions`) enforces unique `(UserId, IdempotencyKey)` with conflict rejection (`409 IDEMPOTENCY_CONFLICT`) and 2-minute stale `InProgress` lease reclaim (F-04).

## 5. Safeguarding Precedence
- `safety.classify_utterance` runs before planning, capability discovery, workflow persistence, and Gemini calls, preserving immediate-danger responses and helplines `112` / `1098`.
