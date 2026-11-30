# H4 — MindCare ASP.NET Core Action Executor

## Overview

H4 adds the centralized ASP.NET Core Action Executor that validates, authorizes, confirms, and dispatches capability requests from either authenticated web users or the Python Voice Worker (`X-MindCare-Service-Token`).

## Architecture

- **Models** (`DotNet_Project/DTOs/CapabilityRegistryDtos.cs`):
  - `CapabilityExecutionStatus`: `Completed`, `NeedsConfirmation`, `Rejected`, `ValidationFailed`, `Failed`.
  - `CapabilityExecutionRequest`, `CapabilityExecutionResult`, `CapabilityExecutionError`.
  - `CapabilityExecutionContext` (includes `ConfirmedByUser`).
- **Execution Pipeline** (`DotNet_Project/Services/Capabilities/Execution/ActionExecutor.cs`):
  - `IActionExecutor` / `ActionExecutor` enforces sequential execution:
    1. Request & context validation
    2. `ICapabilityRegistry` lookup
    3. `IsEnabled` check
    4. `ICapabilityParameterValidator` validation
    5. `ICapabilityAuthorizationService` role, buddy-mode, and `ChildProfile` ownership check
    6. `RequiresConfirmation` check (returns `NeedsConfirmation` if unconfirmed)
    7. `ICapabilityHandler` lookup (duplicate handler IDs rejected at startup)
    8. Handler execution with safe exception handling and normalized `CapabilityExecutionResult`
- **Handlers** (`DotNet_Project/Services/Capabilities/Handlers/CoreCapabilityHandlers.cs`):
  - `breathing.start` (`BreathingStartHandler`): returns structured Box/Gentle breathing steps (`started: true, completed: false`).
  - `game.start` (`GameStartHandler`): supports approved `Grounding` and `Affirmations` activities.
  - `journal.draft` (`JournalDraftHandler`): returns non-persisted reflection prompts (`persisted: false`).
  - `journal.submit` (`JournalSubmitHandler`): requires confirmation, delegates to `IJournalService.SubmitAsync`, prevents duplicate same-day entries, and never echoes private journal text.
  - `mood.record` (`MoodRecordHandler`): delegates to `IMoodService.CheckInAsync` using `MoodService.ValidMoods` (`Great`, `Good`, `Okay`, `Low`, `Worried`).
- **HTTP Endpoint** (`DotNet_Project/Controllers/CapabilitiesController.cs`):
  - `POST /api/capabilities/execute` supports cookie + antiforgery auth (`Parent`/`Child`) or `X-MindCare-Service-Token` + `SessionId` resolved via `IVoiceSessionService.GetAuthorizedSessionAsync`.
