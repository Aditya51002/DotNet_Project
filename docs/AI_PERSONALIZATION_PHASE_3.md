# MindCare — Phase 3: Advanced AI Personalization & Intelligence

**Status:** Implemented  
**Roles Preserved:** `Parent` and `Child` only (no counselor/teacher/admin roles added)

---

## 1. AI Memory Architecture

Structured SQLite-backed memory (`AIMemoryItem` in [AIMemoryModels.cs](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/DotNet_Project/Models/AIMemoryModels.cs)) stores bounded, non-sensitive, cross-conversation context without introducing a vector database:

- **Strict Ownership:** Every record has `OwnerType` (`"Child"` or `"Parent"`) and is scoped to either `ChildProfileId` or `ParentUserId`.
- **Categories:** `CommunicationPreference`, `Interest`, `ActivityPreference`, `Goal`, `HelpfulCoping`, `ConversationSummary`.
- **Confidence Tracking:** Automatically extracted items are tagged `Inferred`; user-edited/confirmed items are tagged `Confirmed`.
- **Expiration:** Supports `ExpiresAt` filtering on every read (conversation summaries expire after 30 days; interests/goals after 30–90 days).

---

## 2. Memory Extraction, Validation, and Management

- `AIMemoryService` ([AIMemoryService.cs](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/DotNet_Project/Services/AIMemoryService.cs)) extracts explicit user-stated preferences/interests/goals from safe messages.
- `IsSafeMemoryCandidate` rejects crisis/safety-tier messages (`BuddySafetyEvaluator.Classify != Safe`), diagnostic/clinical terms, email/phone patterns, and sensitive terms (`journal`, `password`, `secret`).
- Users can list, update (confirming the value), and delete their own memories via `/api/chat/memories` (Child) and `/api/parent-buddy/memories` (Parent) with `[ValidateAntiForgeryToken]` on mutations.

---

## 3. Child Buddy Personalization

`ChatService` combines `ChildContextDto`, child-scoped `AIMemoryItem`s, and C#-computed `ActionPlanFeedbackSummary` via `AIContextFormatter.FormatMemoryAndFeedback` into `GeminiAiService.GenerateBuddyReplyAsync`. After each reply, `AIMemoryService.ExtractAndStoreFromChildTurnAsync` updates non-sensitive preferences and conversation summaries.

---

## 4. Parent Buddy Copilot Improvements

`ParentBuddyService` combines parent-scoped `AIMemoryItem`s with `ParentContextDto` and (when an owned `childProfileId` is selected) the child's C#-computed `ActionPlanFeedbackSummary` (helpful categories, low-rated/skipped categories, already-assigned titles) without ever exposing raw journal entries, private child Buddy messages, or child `AIMemoryItem`s.

---

## 5. Feedback-Based Recommendation Logic

`ActionPlanService.GetChildFeedbackSummaryAsync` computes per-category average ratings, helpful categories (`>= 4.0`), unhelpful/skipped categories (`<= 2.5` or `>= 2` skips), and recent assigned titles in C#. `ActionPlanSuggestionService` injects these signals into `GeminiAiService.GenerateActionPlanSuggestionsAsync`, filters out duplicate/already-pending titles and prohibited clinical terms, and uses feedback-aware fallback suggestions when Gemini is unavailable. Parents retain full approval control.

---

## 6. Conversation Summarization

When a conversation reaches 6+ messages, `AIMemoryService` generates a bounded `ConversationSummary` (`<= 250` chars, 30-day expiry) scoped strictly to `(OwnerType, OwnerId, ConversationId)`. Child summaries are never shared with Parent Buddy.

---

## 7. Privacy & Safety Safeguards

- Cross-child and parent-child memory isolation enforced in all `AIMemoryService` queries and controller endpoints.
- Untrusted user messages remain isolated inside `<untrusted_user_input>` tags in `GeminiAiService`.
- `BuddySafetyEvaluator` and `ParentBuddySafetyEvaluator` continue to enforce immediate-danger and non-clinical boundaries regardless of memory content.

---

## 8. Database Changes

- Added `AIMemoryItems` table via SQLite migration `AddAIMemoryItems`.

---

## 9. Testing Results

Added [AIPersonalizationPhase3Tests.cs](file:///home/shreyanshp0/Shared/DotNet_Project/DotNet_Project/DotNet_Project.Tests/AIPersonalizationPhase3Tests.cs) covering memory extraction/validation/update/delete/expiration, cross-child & parent-child isolation, bounded conversation summarization, cross-conversation continuity, feedback-driven recommendation filtering, and Gemini fallback.

---

## 10. Known Limitations

- Memory extraction uses deterministic pattern matching rather than an extra LLM call per chat turn, keeping latency and token cost minimal.
- Memories are managed via JSON API endpoints (`/api/chat/memories`, `/api/parent-buddy/memories`); a dedicated UI management modal can be added in a future UI polish pass.
