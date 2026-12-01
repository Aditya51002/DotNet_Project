# MindCare Universal Worker Agent — Phase H5 Integration Guide

**Date:** 2026-12-01

---

## 1. Python Runtime Server (`apps/agent/worker/http_server.py`)
- Exposes `GET /health`, `POST /worker/turn`, `POST /worker/resume-info`, `POST /worker/resume-approval`, `POST /worker/cancel`.
- Authenticated via `X-MindCare-Service-Token` (`MINDCARE_SERVICE_TOKEN`, constant-time `hmac.compare_digest`).

## 2. ASP.NET Integration (`WorkerBuddyController` & `WorkerAgentClient`)
- Configured via `WorkerAgent:BaseUrl` and `LiveKit:ServiceToken` / `MINDCARE_SERVICE_TOKEN`.
- Preserves `ConversationId` across chat and voice (`ChatMessages` / `ParentChatMessages`).
- Emits verified `navigationRoute` instructions (restricted to internal `/` routes) only after H4 execution succeeds.

## 3. Known Limitations
- Full browser DOM/Playwright execution and live Gemini/LiveKit/Sarvam end-to-end validation belong to **Phase H6**.
- If `WorkerAgent:BaseUrl` is not configured, text chat falls back to `ChatService` / `ParentBuddyService` without executing H4 capabilities.
