# MindCare Universal Worker Agent — Phase H5 Frontend Context Contract

**Date:** 2026-12-01

---

## 1. `window.MindCarePageContext.getContext()` (`wwwroot/js/page-context.js`)

```json
{
  "routeKey": "journal",
  "pageTitle": "My Journal - MindCare",
  "feature": "Journal",
  "availableActions": ["journal.draft", "journal.submit", "journal.get_entries"],
  "fields": [{ "name": "bestPart", "type": "text", "label": "Best part of today" }],
  "selectedRecordId": null,
  "unsavedValues": { "bestPart": "..." }
}
```

## 2. Security & Privacy Rules
- Never serializes full DOM, raw HTML, `input[type="hidden"]`, `input[type="password"]`, or `__RequestVerificationToken`.
- Client-side `SENSITIVE_KEY_RE` and server-side `WorkerBuddyController.SanitizePageContext` strip `password`, `token`, `secret`, `antiforgery`, `csrf`, and `credential` keys.
- Parent pages and `Parent` role requests strip any `journal` keys from `unsavedValues`.
- Page context is treated as untrusted hints; ASP.NET independently resolves `UserId`, `Role`, and `ChildProfileId` ownership.
