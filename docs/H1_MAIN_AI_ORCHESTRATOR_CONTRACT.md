# H1 — MindCare Main AI Foundation & Worker Orchestrator Contract

**Status:** Implemented (Main AI Capability Reasoning + Validated Contract + `StubWorkerOrchestrator`)

---

## 1. Architecture

```text
User (Child / Parent)
  │
  ▼
MindCareAssistant (Safety Gate -> Capability Reasoning -> Normal Gemini Pipeline)
  │  CapabilityRequest (Pydantic-validated, role-scoped)
  ▼
WorkerOrchestratorProtocol (StubWorkerOrchestrator in H1)
  │  CapabilityResult (completed | needs_clarification | needs_confirmation | rejected | unavailable)
  ▼
ASP.NET Capability Registry / Executor (H2/H3)
```

---

## 2. Structured Contract (`apps/agent/capabilities.py`)

- **`CapabilityRequest`:** Validates `request_id`, `session_id`, `mode` (`child_buddy` | `parent_buddy`), `user_id`, `child_profile_id`, `capability`, `parameters` (max 12 keys), `language`, `requires_confirmation`, `confirmed_by_user`, and `rationale`.
- **Role-Capability Isolation:**
  - `child_buddy`: `log_mood_checkin`, `start_relaxation_exercise`, `complete_action_item`, `create_support_request`, `save_memory_preference`.
  - `parent_buddy`: `get_child_wellbeing_summary`, `request_action_plan_suggestions`, `approve_action_plan_suggestion`, `acknowledge_support_request`, `save_memory_preference`.
- **Confirmation Policy:** `create_support_request` and `approve_action_plan_suggestion` enforce `requires_confirmation=True`.

---

## 3. Worker Orchestrator (`apps/agent/orchestrator.py`)

- `WorkerOrchestratorProtocol` defines `async def dispatch(request: CapabilityRequest) -> CapabilityResult`.
- `StubWorkerOrchestrator` validates role permissions, checks required parameters (`needs_clarification`), enforces user confirmation (`needs_confirmation`), and returns `unavailable` for H2/H3 execution.

---

## 4. Safety & Language Preservation

- `MindCareAssistant.llm_node` runs `safety.is_uncertain_transcript` and `safety.classify_utterance` (`IMMEDIATE_DANGER`) **before** `evaluate_capability`.
- Normal conversation (`requires_capability=False`) continues through the existing `prepare_turn` + Gemini LLM + Sarvam STT/TTS pipeline unchanged, preserving English, Hindi, and Hinglish support.
