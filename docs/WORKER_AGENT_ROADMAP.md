# MindCare Universal Worker Agent — Implementation Roadmap (H0–L)

**Date:** 2026-12-01

---

## Phase H0 — Architecture & Repository Audit *(Complete)*
- **Deliverables**: `WORKER_AGENT_H0_AUDIT.md`, `WORKER_AGENT_CAPABILITY_MATRIX.md`, `WORKER_AGENT_ARCHITECTURE.md`, `WORKER_AGENT_ROADMAP.md`.
- **Acceptance**: Baseline .NET (116/116) and Python (146/146) tests verified; zero code changes.

## Phase H1 — Python Main AI Agent (LangChain + LangGraph) *(Complete)*
- **Prerequisites**: H0 approved; pinned `langchain==1.5.2`, `langchain-google-genai==4.5.3`, `langgraph==1.2.24` in `voice-agent/requirements.txt`.
- **Deliverables**: `voice-agent/apps/agent/worker/` (`WorkerAgentState`, `IntentClassifier`, `resolve_context`, `CapabilityClient`, `build_execution_plan`, `evaluate_approval`, `build_main_agent_graph`, `MainAIAgent`), 7 deterministic tests (`153 passed`), `WORKER_AGENT_H1_IMPLEMENTATION.md`, and `WORKER_AGENT_H1_TESTING.md`.
- **Status**: Complete. H2–L remain unimplemented.

## Phase H2 — LangGraph Worker Orchestrator *(Complete)*
- **Prerequisites**: H1.
- **Deliverables**: `orchestrator_schemas.py`, `orchestrator_state.py`, `capability_executor.py`, `workflow_persistence.py`, `orchestrator_graph.py`, `orchestrator.py` (LangGraph `StateGraph`, `interrupt`/`Command(resume=...)`, dependency/cycle validation, bounded retries, `WorkflowStateStore`), 6 deterministic tests (`159 passed`), `WORKER_AGENT_H2_IMPLEMENTATION.md`, and `WORKER_AGENT_H2_TESTING.md`.
- **Status**: Complete. H3–L remain unimplemented.

## Phase H3 — ASP.NET Capability Registry *(Complete)*
- **Prerequisites**: H0.
- **Deliverables**: Extended `CapabilityDefinition` (`Version`, `Tags`, `RequiredContext`, `OutputSchema`, `ReadOnly` risk), `ICapabilityRegistry.Query` / `GetCategoriesForRole`, 21 real MindCare capabilities in `CapabilityRegistry`, `WorkerCapabilitiesController` (`/api/worker/capabilities`), aligned Python `HttpCapabilityClient`, .NET & Python contract tests, and H3 docs.
- **Status**: Complete. H4–L remain unimplemented.

## Phase H4 — ASP.NET Action Executor & Authorization Hardening *(Complete)*
- **Prerequisites**: H3.
- **Deliverables**: `WorkerActionsController` (`/api/worker/actions/execute`, `/api/worker/actions/confirm`), `WorkerActionCoordinator` with durable `(UserId, IdempotencyKey)` deduplication (`WorkerActionExecutions`) and server-authoritative one-time confirmation tokens (`WorkerActionConfirmations`), 22 explicit `ICapabilityHandler` implementations, and `HttpCapabilityExecutor` H4 contract integration.
- **Status**: Complete. H5–H6 remain unimplemented.

## Phase H5 — Frontend Context & Python/ASP.NET Integration *(Complete)*
- **Prerequisites**: H2, H4.
- **Deliverables**: Unified routing from both Chat (`WorkerBuddyController` + `WorkerAgentClient`) and Voice (`MindCareAssistant` + `WorkerRuntimeService`) into the H1/H2 LangGraph pipeline, sanitized frontend page-context (`page-context.js`), Global Buddy approval/clarification UI (`floating-buddy.js`), and FastAPI worker runtime (`http_server.py`).
- **Status**: Complete. H6 remains unimplemented.

## Phase H6 — End-to-End Testing, Reliability & Security Validation *(Complete — Ready for Controlled Demo)*
- **Prerequisites**: H5.
- **Deliverables**: Security hardening (strict navigation allowlist, H3 ended-session rejection, stale idempotency lease recovery, planner capability ID alignment, correlation IDs), regression suites (`173` Python / `125` .NET), migration verification on `mindcare.db` copy, and H6 audit/security/testing/deployment/final status docs.

## Phase H7 — Global Conversation Continuity & Voice Agent Capability Reliability *(Complete)*
- **Prerequisites**: H6.
- **Deliverables**: `GET /api/worker/buddy/active-conversation`, `POST /api/worker/buddy/end-conversation`, `beforeunload` non-destructive mic cleanup, wired `WorkerRuntimeService` + `on_navigation` in `main.py` / `mindcare_assistant.py`, `childName` server resolution, and follow-up `"that page"` context tracking.

## Phase H8 — MindCare Context Intelligence & Parent Buddy Awareness *(Complete)*
- **Prerequisites**: H7.
- **Deliverables**: `IMindCareContextService` (`WorkflowInstances` durable conversation context), `GET/POST /api/worker/buddy/context`, automatic child name resolution & active child continuity, `mood.get_trends` & parent `assessment.get_history`, real parent routes with `?childId=`, report-grounded follow-ups, and H8 regression suites (`test_worker_h8_context_intelligence.py`, `WorkerContextIntelligenceH8Tests.cs`).

## Phase H8.1 — Worker Agent Runtime Integration Repair *(Complete)*
- **Prerequisites**: H8.
- **Deliverables**: Authoritative shared Text + Voice `ConversationId` & tombstone end-conversation isolation, `WorkerExecutionTokenService` (`X-MindCare-Execution-Token`) + `HttpWorkflowStateStore` `stepsJson` fix, explicit `WorkerRoutingCategories`/`WorkerRoutingStatuses` (blocking silent fallback on app requests), `EvidenceResponseGenerator` grounded over standardized v2.0 report contracts (`previousWeekComparison`, `NotGenerated`/`NoData`/`InvalidChild`/`Unauthorized`), role-separated navigation allowlists + `voice-buddy.js` `navigation` handler + `POST /api/worker/buddy/confirm-navigation`, live dual-server Section 13 E2E verification, and H8.1 documentation + test suites (`test_worker_h8_1_integration.py`, `WorkerIntegrationH8_1Tests.cs`).

## Phase I — Website Navigation & Activity Orchestration
- **Deliverables**: Natural-language navigation (`navigation.open_page`) and Relaxation Corner orchestration (`breathing.start`, `game.start`).

## Phase J — Journaling, Mood Tracking, Assessments & Personal History
- **Deliverables**: End-to-end conversational journaling (draft -> review -> explicit save), mood check-ins, and 10-question assessment assistance.

## Phase K — Interactive Experiences, Stories & Wellbeing Exercises
- **Deliverables**: Guided interactive wellbeing flows (grounding, affirmations, age-appropriate reflections).

## Phase L — Advanced Proactive Assistance
- **Deliverables**: Opt-in, non-intrusive reminders and contextual follow-ups grounded in R1–R5 wellbeing data and `AIMemoryItem` preferences.
