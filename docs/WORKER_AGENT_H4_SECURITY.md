# MindCare Universal Worker Agent — Phase H4 Security & Privacy

**Date:** 2026-12-01

---

## 1. Authentication & Service-Token Validation
- Cookie requests require ASP.NET Identity authentication (`Parent` or `Child`) and valid Antiforgery tokens.
- Service requests (`X-MindCare-Service-Token`) use constant-time comparison (`CryptographicOperations.FixedTimeEquals`), never log tokens, and require an active, non-ended `VoiceSession` started within 2 hours whose `UserId` resolves to an existing `ApplicationUser` with `Parent` or `Child` role.
- Client-supplied `UserId` or `Role` fields are never accepted.

## 2. Authorization & Parent-Child Ownership
- `CapabilityAuthorizationService` enforces `AllowedRoles`, `AllowedBuddyModes`, `IsEnabled`, and `RequiresChildOwnership`.
- Child requests are bound to the authenticated child's `ChildProfile`; targeting another child returns `403 Forbidden`.
- Parent requests must specify a `ChildProfileId` owned by `ParentUserId`; otherwise `403 Forbidden`.
- Authorization runs before idempotency lookup so cached results can never bypass access control.

## 3. Server-Authoritative Confirmation
- `WorkerActionConfirmations` binds `(ConfirmationToken, UserId, CapabilityId, TaskId, StepId, InputHash, ExpiresAt)` with a 10-minute TTL.
- Only authenticated user sessions (`POST /api/worker/actions/confirm`) can approve a token; service tokens cannot self-approve.
- Execution atomically transitions `Approved -> Consumed` (`ExecuteUpdateAsync`), preventing reuse, cross-user approval, expired tokens, or post-approval input tampering.

## 4. Safety & Privacy Boundaries
- `journal.submit` never echoes raw journal text in `Summary` or `Data`.
- Parent-facing handlers (`parent.get_child_summary`, `insights.get_weekly`, `insights.get_daily_summary`, `reports.get_latest`) return only parent-safe summaries and counts, never raw child journals or private transcripts.
- `navigation.open_page` restricts destinations to an explicit allowlist of internal routes filtered by role.
