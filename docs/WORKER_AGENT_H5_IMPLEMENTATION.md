# MindCare Universal Worker Agent — Phase H5: Frontend Context & End-to-End Integration

**Date:** 2026-12-01  
**Status:** Completed (H6 not started)

---

## 1. End-to-End Architecture

- **Frontend (`_FloatingBuddy.cshtml`, `floating-buddy.js`, `page-context.js`)**: Captures sanitized page context and routes text turns to `POST /api/worker/buddy/turn`, clarification replies to `/api/worker/buddy/resume-info`, and approvals through H4 `POST /api/worker/actions/confirm` + `/api/worker/buddy/resume-approval`.
- **ASP.NET (`WorkerBuddyController`, `WorkerAgentClient`)**: Resolves authoritative Identity (`UserId`, `Role`, `ChildProfileId`, `AuthorizedChildIds`), sanitizes `pageContext`, calls Python `WorkerRuntimeService` over `X-MindCare-Service-Token`, and persists conversation history in `ChatMessages` / `ParentChatMessages`. Falls back cleanly to `ChatService` / `ParentBuddyService` for conversational turns when Python worker runtime is unconfigured/unavailable.
- **Python (`WorkerRuntimeService`, `http_server.py`, `MindCareAssistant`)**: Connects both Text (FastAPI `/worker/turn`, `/worker/resume-info`, `/worker/resume-approval`, `/worker/cancel`) and Voice (`MindCareAssistant.evaluate_capability`) to the same H1 `MainAIAgent` + H2 `WorkerOrchestrator` + H3 `HttpCapabilityClient` + H4 `HttpCapabilityExecutor` pipeline.

---

## 2. Approval, Clarification & Recovery

- **Approval UX**: `#floatingBuddyApprovalCard` displays the proposed capability and description with Confirm/Cancel buttons. Confirm invokes `POST /api/worker/actions/confirm` (H4 cookie + antiforgery) before calling `/api/worker/buddy/resume-approval`. Voice never self-approves on an ambiguous spoken "yes".
- **Clarification UX**: `AWAITING_INFORMATION` stores `pendingTask` in `sessionStorage` keyed by `conversationId`; the next message resumes the task via `/api/worker/buddy/resume-info`.
- **Persistence & Restart Recovery**: `WorkerOrchestrator` persists checkpoints to `HttpWorkflowStateStore` (`/api/capabilities/workflows`) and rehydrates pending state on resume if `MemorySaver` was cleared by a process restart.
