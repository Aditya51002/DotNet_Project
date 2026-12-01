# Phase H8.1 — Security, Privacy & Observability Controls

**Date:** 2026-12-01

## 1. Authentication & Authorization Hardening
- **Authoritative Server Identity:** Neither text nor voice clients can assert `userId`, `role`, `childProfileId`, or `"default"` as authorization. ASP.NET derives identity from cookie auth or verified `VoiceSession`, and revalidates `UserManager` users, roles, and `ChildProfile` ownership on every execution.
- **Signed Short-Lived Execution Tokens (`WorkerExecutionTokenService`):** Text-chat Python-to-ASP.NET calls authenticate using `X-MindCare-Service-Token` paired with an HMAC-SHA256 signed `X-MindCare-Execution-Token` (10-minute TTL) bound to `userId`, `role`, `conversationId`, `childProfileId`, and `authorizedChildIds`.
- **Child Ownership Revalidation:** Verified in `MindCareContextService`, `ExtendedCapabilityHandlers.StandardizedReportHelpers`, `WorkerActionsController`, `WorkerBuddyController.ConfirmNavigation`, and `WorkerRuntimeService._resolve_parent_child` + follow-up ownership checks.

## 2. Navigation Allowlist & Cross-Role Isolation
- Backend (`WorkerBuddyController.ValidateApprovedNavigationRoute`) and frontend (`floating-buddy.js`, `voice-buddy.js`, `buddy.js`) enforce separate `Parent` and `Child` allowlists.
- Protocol-relative paths (`//`), backslashes (`\`), scheme colons (`:`), unapproved paths, cross-role routes (e.g., Parent navigating to `/Child/Mood`), and `?childId=` parameters not owned by the authenticated Parent are rejected cleanly.
- Frontend navigation confirmation (`POST /api/worker/buddy/confirm-navigation`) re-validates destination and ownership before recording confirmation.

## 3. Parent/Child Privacy Boundaries
- Parent evidence allowlists (`_ALLOWED_STRUCTURED_KEYS`) and `ParentBuddy` handlers never return raw child journal entries, child private buddy transcripts, auth tokens, or diagnostic medical claims.
- All outputs pass MindCare safety filters (`ParentBuddySafetyEvaluator` / `safety.validate_output`), and `IMMEDIATE_DANGER` utterances trigger immediate safeguarding ahead of workflow planning.

## 4. Structured Diagnostics (Observability)
- `WorkerBuddyController.LogTurnDiagnostics` and `WorkerRuntimeService._log_turn_diagnostics` log `CorrelationId`, `RequestId`, `ConversationId`, `InputSource`, `Role`, resolved `ChildProfileId`, `RoutingCategory`, `RoutingStatus`, `TaskStatus`, capability IDs, `ResultStates`, and `NavigationRoute`.
- Sensitive transcripts, raw journals, tokens, and clinical text are never logged.
