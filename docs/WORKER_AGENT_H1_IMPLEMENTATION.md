# MindCare Universal Worker Agent — Phase H1: Python Main AI Agent

**Date:** 2026-12-01  
**Status:** Completed (H2–H6 not started)

---

## 1. Main Agent Architecture

The Python Main AI Agent (`voice-agent/apps/agent/worker/`) implements modality-independent reasoning and planning for both `chat` and `voice` inputs using **LangChain** and **LangGraph**, without executing actions or touching SQLite directly.

### Modules Created
- `apps/agent/worker/schemas.py`: Pydantic models (`IntentType`, `TaskStatus`, `AuthenticatedUserContext`, `MainAgentRequest`, `IntentResult`, `CapabilitySpec`, `PlanStep`, `ExecutionPlan`, `MainAgentResponse`).
- `apps/agent/worker/state.py`: Typed `WorkerAgentState(TypedDict)`.
- `apps/agent/worker/errors.py`: `WorkerAgentError`, `UnauthorizedContextError`, `CapabilityRegistryUnavailableError`, `ModelOutputValidationError`.
- `apps/agent/worker/capability_client.py`: Abstract `CapabilityClient`, `UnavailableCapabilityClient`, and `HttpCapabilityClient` (queries `/api/capabilities` without fabricating capabilities).
- `apps/agent/worker/intent_classifier.py`: LangChain `ChatPromptTemplate` + `ChatGoogleGenerativeAI.with_structured_output(IntentResult)` reusing `packages.core.config.get_settings().gemini_api_key` and `llm_model`, plus `apps.agent.safety.sanitize_untrusted_passage`.
- `apps/agent/worker/context_resolver.py`: Role-scoped context resolution (`child_self_only` vs `parent_safe_only`), ownership validation, and ordinal page-field resolution (e.g., `"second field"`).
- `apps/agent/worker/planner.py` & `approval_policy.py`: Plans using only discovered capabilities; distinguishes `journal.draft` from explicit `journal.submit` (`requires_approval = True`).
- `apps/agent/worker/response_builder.py`: Clarification and final response formatting.
- `apps/agent/worker/graph.py` & `agent.py`: Compiled LangGraph `StateGraph(WorkerAgentState)` and `MainAIAgent.process(MainAgentRequest)`.

---

## 2. LangChain & LangGraph Details

- **Packages Added (`voice-agent/requirements.txt`)**:
  - `langchain==1.5.2`
  - `langchain-google-genai==4.5.3`
  - `langgraph==1.2.24`
- **LangGraph Nodes & Conditional Transitions**:
  1. `resolve_auth_context` -> `safety_precheck`
  2. `safety_precheck` -> `END` (on `IMMEDIATE_DANGER`) | `understand_request`
  3. `understand_request` -> `prepare_response` (on `ModelOutputValidationError`) | `resolve_relevant_context`
  4. `resolve_relevant_context` -> `prepare_response` (on `UnauthorizedContextError`) | `validate_plan` (for `CONVERSATION`/`UNKNOWN`) | `discover_capabilities`
  5. `discover_capabilities` -> `generate_plan` -> `validate_plan`
  6. `validate_plan` -> `ask_clarification` (missing info/ambiguous/unknown) | `evaluate_approval` (valid plan) | `prepare_response` (unavailable/error)
  7. `ask_clarification` / `evaluate_approval` -> `prepare_response` -> `END`

---

## 3. Safety, Privacy & Persistence Boundaries

- Reuses `apps.agent.safety.classify_utterance` and `immediate_danger_response` before any LLM intent classification.
- `user_id` and `user_role` originate strictly from `AuthenticatedUserContext`.
- H1 produces plans only (`TaskStatus.PLANNED` / `AWAITING_APPROVAL` / `AWAITING_INFORMATION`); durable workflow execution and ASP.NET registry expansion belong to H2–H4.
