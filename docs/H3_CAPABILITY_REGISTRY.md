# H3 — MindCare ASP.NET Core Capability Registry

**Status:** Implemented (Centralized Catalogue, Authorization Service, Parameter Validator & Read-Only Discovery API)

---

## 1. Architecture

```text
Python Worker Orchestrator (H2)
  │  Authenticated Request
  ▼
ICapabilityRegistry (Singleton Catalogue)
  ├── ICapabilityAuthorizationService (Role, BuddyMode, IsEnabled, ChildProfile Ownership)
  └── ICapabilityParameterValidator (Allowlist keys, Types, Enums, Ranges, MaxLength)
  │
  ▼
H4 Action Executor (Future)
```

---

## 2. Initial Capability Catalogue

| Capability ID | Allowed Roles | Allowed Buddy Modes | Confirmation | Risk | Child Ownership |
|---|---|---|---|---|---|
| `breathing.start` | `Child` | `ChildBuddy` | No | `Low` | Yes |
| `game.start` | `Child` | `ChildBuddy` | No | `Low` | Yes |
| `journal.draft` | `Child` | `ChildBuddy` | No | `Low` | Yes |
| `journal.submit` | `Child` | `ChildBuddy` | **Yes** | `Medium` | Yes |
| `mood.record` | `Child` | `ChildBuddy` | No | `Low` | Yes |
| `assessment.start` | `Child` | `ChildBuddy` | **Yes** | `Medium` | Yes |
| `activity.recommend` | `Child`, `Parent` | `ChildBuddy`, `ParentBuddy` | No | `Low` | Yes |

---

## 3. Security & Validation Rules

- **Disabled capabilities** (`IsEnabled = false`) are never authorized (`DISABLED`).
- **Role & Buddy Mode Isolation:** Checked server-side against `AllowedRoles` and `AllowedBuddyModes`.
- **Child Ownership:** `Child` users can only target their own `ChildProfile`; `Parent` users must supply a `ChildProfileId` they own (`OWNERSHIP_DENIED` / `OWNERSHIP_REQUIRED` otherwise).
- **Strict Parameter Allowlist:** `CapabilityParameterValidator` rejects unknown keys, wrong JSON types, enum mismatches, out-of-range integers, and oversized strings.
- **Discovery API:** `GET /api/capabilities` and `GET /api/capabilities/{id}` return only enabled capabilities permitted for the authenticated user's role.
