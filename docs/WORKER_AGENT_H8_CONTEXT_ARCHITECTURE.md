# MindCare Universal Worker Agent — Phase H8 Context Architecture

**Date:** 2026-12-01

## 1. Typed Context Model
- **ASP.NET (`WorkerContextDtos.cs`)**: `MindCareResolvedContextDto`, `LinkedChildContextDto`, `ConversationContextDto`, `LastReportContextDto`, `PendingClarificationContextDto`, `ConversationTurnHistoryDto`.
- **Python (`schemas.py`)**: `AuthenticatedUserContext` extended with `parent_name`, `linked_children`, `conversation_context` (`ConversationContextModel`).

## 2. Authoritative Ownership & Lifecycle
- **ASP.NET `MindCareContextService`** is authoritative for `UserId`, `UserRole`, `AuthorizedChildIds`, `LinkedChildren`, and parent-safe categories.
- **Durable Persistence**: `ConversationContextDto` is persisted per `(UserId, ConversationId)` in `WorkflowInstances` (`WorkflowType = "BuddyConversationContext"`, deterministic 64-char SHA256 `WorkflowId`), surviving navigation, browser refresh, text/voice switches, and Python worker restarts.
- **Revalidation & Cleanup**: Every turn revalidates `ActiveChildProfileId` against `AuthorizedChildIds`. `POST /api/worker/buddy/end-conversation` marks the context `COMPLETED`.
