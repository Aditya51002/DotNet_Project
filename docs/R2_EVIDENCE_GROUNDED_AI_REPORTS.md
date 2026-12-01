# MindCare R2 — Evidence-Grounded AI Report Intelligence

**Date:** 2026-12-01  
**Status:** Completed (awaiting approval before R3)

---

## 1. R1 Prerequisite Verification

Before starting R2, R1 was verified:
- `WellbeingReportDataService`, `ReportingPeriod`, `ReportingTimeZone`, and `ChildProfilePolicy` are present and integrated across Weekly Insights, Daily Wellbeing Summary, and Detailed Report.
- All 6 R1 tests (`ReportDataFoundationR1Tests`) and 94 existing tests passed (100/100).

---

## 2. Existing AI Report-Generation Architecture

See [R2_AI_REPORT_AUDIT.md](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/docs/R2_AI_REPORT_AUDIT.md) for the pre-implementation audit.

---

## 3. Files Changed

### Created
- `DotNet_Project/DTOs/EvidenceGroundedReportDtos.cs`
- `DotNet_Project/Services/AIReportValidationService.cs`
- `DotNet_Project.Tests/EvidenceGroundedAIReportsR2Tests.cs`
- `docs/R2_AI_REPORT_AUDIT.md`
- `docs/R2_EVIDENCE_GROUNDED_AI_REPORTS.md`

### Modified
- `DotNet_Project/Program.cs` (registered `IAIReportValidationService`)
- `DotNet_Project/DTOs/WellbeingReportDtos.cs` & `DotNet_Project/Services/WellbeingReportDataService.cs` (added parent-safe `EvidenceRecords` catalog)
- `DotNet_Project/DTOs/WellbeingEvidenceDtos.cs` & `DotNet_Project/Services/WellbeingEvidenceService.cs` (propagated `EvidenceRecords`)
- `DotNet_Project/DTOs/DailyWellbeingDtos.cs`, `WeeklyInsightDtos.cs`, `ApiModels.cs` (added `List<ReportFinding> Findings`)
- `DotNet_Project/Services/DailyWellbeingAnalysisService.cs`, `WeeklyInsightService.cs`, `GeminiAiService.cs`, `Controllers/ParentController.cs` (prompt updates, validation, deterministic evidence-grounded findings)

---

## 4. New or Improved Report Models

`DotNet_Project/DTOs/EvidenceGroundedReportDtos.cs`:
- `EvidenceSourceType`: `MoodEntry`, `JournalEntry`, `Assessment`, `ExerciseSession`
- `EvidenceStrength`: `Insufficient`, `Limited`, `Moderate`, `Strong`
- `FindingCategory`: `Mood`, `Journal`, `Assessment`, `Activity`, `Coverage`
- `EvidenceReference`: `SourceType`, `SourceId`, `Date`, `Value`
- `ReportFinding` (4-layer structure):
  1. `Observation` (observed facts)
  2. `Interpretation` (cautious possible patterns)
  3. `Limitations` (what cannot be concluded)
  4. `Recommendation` (practical, low-pressure support)

---

## 5. Gemini Input Structure & Synthetic Example

`WellbeingReportDataService` projects parent-safe `EvidenceRecordItem` entries (`SourceType`, `SourceId`, `Date`, `Value`) without raw journal text, mood reasons, or chat/voice transcripts.

### Synthetic Input/Output Example

**Input (`EvidenceRecords`):**
- `MoodEntry:10`, `2026-11-28`, `"Worried"`
- `MoodEntry:11`, `2026-11-29`, `"Worried"`
- `MoodEntry:12`, `2026-11-30`, `"Good"`

**Validated `ReportFinding` Output:**
```json
{
  "id": "finding-001",
  "category": "Mood",
  "title": "Recurring worried check-ins",
  "observation": "Worried was recorded on 2 of 3 mood check-ins during this period.",
  "evidence": [
    { "sourceType": "MoodEntry", "sourceId": "10", "date": "2026-11-28", "value": "Worried" },
    { "sourceType": "MoodEntry", "sourceId": "11", "date": "2026-11-29", "value": "Worried" }
  ],
  "interpretation": "There may have been recurring moments of worry during this period, though other moods may also have been present.",
  "evidenceStrength": "Moderate",
  "limitations": ["The recorded mood check-ins do not establish the underlying cause."],
  "recommendation": "Consider asking gently whether anything felt difficult or uncertain this week."
}
```

---

## 6. Prompt Improvements

- `GeminiAiService.GenerateParentDailySummaryAsync` and `GenerateReportAsync` now enforce the 4-layer distinction (observed facts vs cautious interpretation vs limitations vs support), prohibit fabricating record IDs/dates/values, and validate assessment reports through `AIReportValidationService.ValidateAssessmentReport`.

---

## 7. Evidence Validation Rules (`AIReportValidationService`)

- Rejects empty or malformed JSON (`EMPTY_RESPONSE`, `MALFORMED_JSON`).
- Rejects missing required fields (`MISSING_REQUIRED_FIELDS`) or invalid enums (`INVALID_ENUM`).
- Verifies every `EvidenceReference` against `WellbeingReportData.EvidenceRecords`: rejects unknown `SourceId` (`UNKNOWN_SOURCE_ID`), wrong `Date` (`INVALID_SOURCE_DATE`), wrong `Value` (`INVALID_SOURCE_VALUE`), duplicate references (`DUPLICATE_EVIDENCE`), and missing evidence (`MISSING_EVIDENCE`).
- Rejects claims whose stated counts exceed actual records (`CONTRADICTORY_OBSERVATION`) or whose `EvidenceStrength` exceeds sufficiency (`UNSUPPORTED_EVIDENCE_STRENGTH`).
- Requires explicit `Limitations` when evidence is `Insufficient` or `Limited` (`MISSING_LIMITATIONS`).
- Rejects diagnostic/clinical and privacy-violating terms (`UNSUPPORTED_DIAGNOSIS`, `PROHIBITED_PRIVATE_CONTENT`).

---

## 8. Recommendation Generation

`AIReportValidationService.BuildDeterministicFindings` generates evidence-linked, non-blaming recommendations:
- Repeated worried moods -> gentle check-in about whether anything felt difficult.
- Isolated low mood -> calm check-in without assuming a broader pattern.
- Journal entries -> thank child for reflecting without assuming private text will be shared.
- Relaxation activities -> acknowledge effort without claiming clinical treatment.
- Insufficient/empty data -> encourage supportive opportunities to talk without interpreting missing data negatively.

---

## 9. Privacy and Safety Behavior

- `EvidenceRecordItem` never includes `MoodEntry.Reason`, raw `JournalEntry` text, `ChatMessages`, `ParentChatMessages`, or `VoiceSession` transcripts.
- `BuddySafetyEvaluator`, `ParentBuddySafetyEvaluator`, and `VoiceSafetyService` remain untouched and immediate.

---

## 10. Failure and Fallback Behavior

- When Gemini fails (HTTP error, 429 rate limit, timeout, malformed JSON, or failed validation), `DailyWellbeingAnalysisService`, `WeeklyInsightService`, and `GeminiAiService.GenerateReportAsync` fall back to deterministic summaries and `AIReportValidationService.BuildDeterministicFindings`, preserving existing persisted reports.

---

## 11. Tests Added and Results

Added `DotNet_Project.Tests/EvidenceGroundedAIReportsR2Tests.cs` (5 test methods covering evidence validation, malformed JSON/enums, isolated vs repeated vs empty vs activity-only analysis, Gemini failure fallback, privacy, and `BuddySafetyEvaluator` safety).

Full test suite (`dotnet test DotNet_Project.Tests/DotNet_Project.Tests.csproj --no-restore`): **105 passed, 0 failed, 0 skipped (105 total)**.

---

## 12. Known Limitations

- Existing Razor views (`WeeklyInsights.cshtml`, `DailyWellbeingSummary.cshtml`, `Report.cshtml`) were intentionally not redesigned in R2; `Findings` are populated on the backend DTOs/ViewModels ready for R3 UI presentation.
- `WeeklyInsight` and `DailyWellbeingReport` SQLite tables were not altered (no migrations); `Findings` are computed/validated at generation and retrieval time from `WellbeingReportData`.

---

## 13. Remaining Work for R3

- Update Razor views (`WeeklyInsights.cshtml`, `DailyWellbeingSummary.cshtml`, `Report.cshtml`) to render the 4-layer `ReportFinding` cards, evidence citations, and non-diagnostic framing.
