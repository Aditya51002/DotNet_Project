# MindCare Universal Worker Agent — Phase H3: ASP.NET Capability Registry

**Date:** 2026-12-01  
**Status:** Completed (H4–L not started)

---

## 1. Registry Architecture

- `ICapabilityRegistry` / `CapabilityRegistry` (`Services/Capabilities/CapabilityRegistry.cs`) is the single authoritative catalogue of supported MindCare capabilities, registered as a singleton in `Program.cs`.
- `CapabilityDefinition` (`DTOs/CapabilityRegistryDtos.cs`) supports `Id`, `Name`, `Description`, `Category`, `RiskLevel` (`ReadOnly`, `Low`, `Medium`, `High`), `AllowedRoles`, `AllowedBuddyModes`, `RequiresConfirmation`, `RequiresChildOwnership`, `IsEnabled`, `Version`, `Tags`, `RequiredContext`, `OutputSchema`, and `Parameters`.
- `ICapabilityRegistry.Query(role, category, search, tag, includeDisabled)` filters strictly by server-side role and enabled status.

---

## 2. Registered Capability Catalogue

- **Child & Shared**: `navigation.open_page`, `navigation.open_journal`, `navigation.open_mood`, `navigation.open_insights`, `breathing.start`, `game.start`, `activity.recommend`, `journal.draft`, `journal.submit`, `journal.get_entries`, `mood.record`, `mood.get_today`, `assessment.start`, `assessment.get_history`, `insights.get_child_summary`, `profile.get_current`.
- **Parent-Only**: `navigation.open_parent_dashboard`, `insights.get_weekly`, `insights.get_daily_summary`, `reports.get_latest`, `parent.get_linked_children`, `parent.get_child_summary`.

---

## 3. Security & Privacy Decisions

- `WorkerCapabilitiesController` (`/api/worker/capabilities`) resolves role exclusively from ASP.NET Identity (`User.IsInRole`) or a validated `X-MindCare-Service-Token` + `VoiceSession` (`sessionId`). Client-supplied `?role=` parameters are ignored.
- Disabled or unauthorized capabilities return `404 Not Found` on `GET /api/worker/capabilities/{id}` to avoid leaking capability existence.
- Discovery never executes actions; H4 `ActionExecutor` will independently revalidate all permissions at execution time.
