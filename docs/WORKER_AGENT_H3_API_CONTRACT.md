# MindCare Universal Worker Agent — Phase H3 API Contract

**Date:** 2026-12-01

---

## 1. Endpoints

| Method & Route | Purpose | Auth |
|---|---|---|
| `GET /api/worker/capabilities?category=&search=&tag=` | List enabled capabilities for the authenticated role | Cookie (`Parent`/`Child`) or `X-MindCare-Service-Token` + `sessionId` |
| `GET /api/worker/capabilities/{id}` | Retrieve metadata for one capability if enabled & allowed | Same |
| `GET /api/worker/capabilities/categories` | List categories available to the authenticated role | Same |

---

## 2. Sample Response (`GET /api/worker/capabilities/journal.submit` as Child)

```json
{
  "id": "journal.submit",
  "name": "Submit Daily Journal Entry",
  "description": "Persist a child's private daily journal entry (requires explicit confirmation).",
  "category": "MoodAndJournal",
  "riskLevel": "Medium",
  "allowedRoles": ["Child"],
  "allowedBuddyModes": ["ChildBuddy"],
  "requiresConfirmation": true,
  "requiresChildOwnership": true,
  "isEnabled": true,
  "version": "1.0",
  "tags": [],
  "requiredContext": [],
  "outputSchema": { "type": "object", "description": null, "fields": [] },
  "parameters": [
    { "name": "bestPart", "type": "String", "required": true, "maxLength": 2000, "allowedValues": [] }
  ]
}
```

---

## 3. Python Integration (`HttpCapabilityClient`)

`voice-agent/apps/agent/worker/capability_client.py` calls `GET /api/worker/capabilities` and parses items via `HttpCapabilityClient.parse_registry_payload` into `CapabilitySpec` (`capability_id`, `name`, `description`, `allowed_roles`, `required_parameters`, `requires_confirmation`, `is_enabled`, `risk_level`, `version`, `tags`).
