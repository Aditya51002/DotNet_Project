# MindCare Universal Worker Agent — Phase H6 Deployment & Operations Guide

**Date:** 2026-12-01

---

## 1. Required Configuration
- **ASP.NET (`appsettings.json` / environment)**:
  - `LiveKit:ServiceToken` (or `MINDCARE_SERVICE_TOKEN`): shared secret for Python <-> ASP.NET service calls.
  - `WorkerAgent:BaseUrl`: URL of Python Worker HTTP server (e.g., `http://127.0.0.1:8001`).
  - `ConnectionStrings:DefaultConnection`: SQLite database path.
- **Python (`voice-agent`)**:
  - `MINDCARE_API_BASE_URL`: ASP.NET base URL.
  - `MINDCARE_SERVICE_TOKEN`: must match ASP.NET `LiveKit:ServiceToken`.
  - Bind FastAPI worker runtime (`apps/agent/worker/http_server.py`) to `127.0.0.1` behind a reverse proxy or localhost-only network.

## 2. Database Backup & Rollback
1. Before deploying, back up `mindcare.db`: `cp mindcare.db mindcare.db.bak.$(date +%Y%m%d%H%M%S)`.
2. Apply migrations: `dotnet ef database update --project DotNet_Project/DotNet_Project.csproj`.
3. Rollback: restore `mindcare.db` from backup or run `dotnet ef database update 20261130195400_AddWorkflowInstances` before reverting binaries.
