# MindCare Universal Worker Agent — Phase H7 Security

**Date:** 2026-12-01

---

- `GetActiveConversation` and `EndConversation` are strictly scoped to the authenticated ASP.NET Identity user (`Parent` or `Child`); Parent and Child conversations remain isolated in `ParentChatMessages` vs `ChatMessages`.
- `ResolveParentChildProfileIdAsync` only matches `ChildProfiles` where `ParentUserId == authenticatedUserId`; arbitrary or other parents' child IDs/names are rejected (`403 Forbidden`).
- LiveKit `"navigation"` data events are validated against `APPROVED_NAV_ROUTES` on the client and role-specific allowlists on ASP.NET (`WorkerBuddyController` + `NavigationOpenPageHandler`).
- `InsightsGetWeeklyHandler` returns only parent-safe summaries and counts — never raw child journals or private transcripts.
