# MindCare Universal Worker Agent — Phase H4 API Contract

**Date:** 2026-12-01

---

## 1. Endpoints

| Method & Route | Purpose | Auth |
|---|---|---|
| `POST /api/worker/actions/execute` | Execute a registered capability | Cookie (`Parent`/`Child`) + Antiforgery OR `X-MindCare-Service-Token` + active `sessionId` |
| `POST /api/worker/actions/confirm` | Approve/reject a pending confirmation token | Cookie (`Parent`/`Child`) + Antiforgery ONLY (never service token) |

---

## 2. `POST /api/worker/actions/execute`

### Request (`WorkerActionExecuteRequest`)
```json
{
  "taskId": "task-123",
  "stepId": "step-1",
  "capabilityId": "mood.record",
  "idempotencyKey": "task-123:step-1",
  "input": { "mood": "Happy", "reason": "Sunny day" },
  "conversationId": "conv-1",
  "sessionId": "sess-1",
  "childProfileId": null,
  "confirmationToken": null,
  "correlationId": "corr-1"
}
```

### Response (`WorkerActionExecutionResponse`)
- `status`: `Succeeded` | `AlreadyExecuted` | `AwaitingConfirmation` | `Rejected` | `Failed`
- `executed` (`bool`), `alreadyExecuted` (`bool`)
- `executionId`, `taskId`, `stepId`, `capabilityId`
- `data` (`object`), `summary` (`string`)
- `errorCode`, `errorCategory` (`validation_error`, `approval_required`, `capability_unavailable`, `authorization_failure`, `duplicate_execution`, `capability_execution_failure`)
- `confirmationToken`, `confirmationExpiresAt`, `timestamp`

---

## 3. `POST /api/worker/actions/confirm`

### Request (`WorkerActionConfirmRequest`)
```json
{
  "confirmationToken": "hex-token",
  "approved": true
}
```

### Response (`WorkerActionConfirmResponse`)
```json
{
  "confirmationToken": "hex-token",
  "capabilityId": "journal.submit",
  "taskId": "task-123",
  "stepId": "step-1",
  "status": "Approved",
  "approved": true,
  "expiresAt": "2026-12-01T06:35:00Z"
}
```
