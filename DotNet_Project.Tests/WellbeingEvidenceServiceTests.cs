using System.Text.Json;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;

namespace DotNet_Project.Tests;

public class WellbeingEvidenceServiceTests
{
    [Fact]
    public async Task BuildEvidenceSnapshot_EmptyData_ReturnsMissingCoverageAndInsufficientPatterns()
    {
        var (db, conn, parent, _, child) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        var service = new WellbeingEvidenceService(db);
        var utcNow = new DateTime(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc); // 2026-11-26 15:30 IST

        var snapshot = await service.BuildEvidenceSnapshotAsync(child.Id, utcNow);

        Assert.NotNull(snapshot);
        Assert.Equal(new DateOnly(2026, 11, 26), snapshot!.ReportingDate);
        Assert.Equal(new DateOnly(2026, 11, 20), snapshot.ContextStartDate);
        Assert.Equal(new DateOnly(2026, 11, 26), snapshot.ContextEndDate);
        Assert.Equal(0, snapshot.TotalDailyRecords);
        Assert.Equal(0, snapshot.TotalContextRecords);
        Assert.False(snapshot.IsSufficientForPatterns);
        Assert.Equal(4, snapshot.MissingSources.Count);
        Assert.Empty(snapshot.Observations);
    }

    [Fact]
    public async Task BuildEvidenceSnapshot_RespectsAsiaKolkataBoundaries_AndInsufficientThreshold()
    {
        var (db, conn, _, _, child) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        // Current IST time: 2026-11-26 12:00 IST (06:30 UTC)
        var utcNow = new DateTime(2026, 11, 26, 6, 30, 0, DateTimeKind.Utc);

        // 2026-11-25 18:45 UTC == 2026-11-26 00:15 IST (counts as TODAY in IST)
        var todayIstInUtc = new DateTime(2026, 11, 25, 18, 45, 0, DateTimeKind.Utc);
        // 2026-11-19 18:15 UTC == 2026-11-19 23:45 IST (OUTSIDE 7-day window starting 2026-11-20 IST)
        var outsideWindowInUtc = new DateTime(2026, 11, 19, 18, 15, 0, DateTimeKind.Utc);

        db.MoodEntries.AddRange(
            new MoodEntry { ChildProfileId = child.Id, Mood = "Great", CreatedAt = todayIstInUtc },
            new MoodEntry { ChildProfileId = child.Id, Mood = "Low", CreatedAt = outsideWindowInUtc }
        );
        await db.SaveChangesAsync();

        var service = new WellbeingEvidenceService(db);
        var snapshot = await service.BuildEvidenceSnapshotAsync(child.Id, utcNow);

        Assert.NotNull(snapshot);
        Assert.Equal(1, snapshot!.TotalDailyRecords);
        Assert.Equal(1, snapshot.TotalContextRecords);
        Assert.False(snapshot.IsSufficientForPatterns); // < 3 records
        Assert.Single(snapshot.MoodDistribution);
        Assert.Equal(1, snapshot.MoodDistribution["Great"]);
        Assert.False(snapshot.MoodDistribution.ContainsKey("Low"));
        Assert.False(snapshot.Observations.Single().IsPatternEligible);
    }

    [Fact]
    public async Task BuildParentSafeEvidence_AggregatesCorrectly_ExcludesRawContent_AndIsolatesChildren()
    {
        var (db, conn, parentA, _, childA) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        var parentB = new ApplicationUser { Id = "parent-b-ev", UserName = "pb_ev@test.com", Email = "pb_ev@test.com", FullName = "Parent B" };
        var childBUser = new ApplicationUser { Id = "child-b-ev", UserName = "cb_ev@test.com", Email = "cb_ev@test.com", FullName = "Child B" };
        db.Users.AddRange(parentB, childBUser);
        var childB = new ChildProfile { ChildUserId = childBUser.Id, ParentUserId = parentB.Id, ChildName = "Child B", DateOfBirth = new DateOnly(2016, 1, 1) };
        db.ChildProfiles.Add(childB);
        await db.SaveChangesAsync();

        var utcNow = new DateTime(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc);
        var todayIst = new DateOnly(2026, 11, 26);

        // Seed 3+ records for Child A + sensitive raw text that MUST NOT leak into ParentSafeWellbeingEvidenceDto
        db.MoodEntries.AddRange(
            new MoodEntry { ChildProfileId = childA.Id, Mood = "Good", Reason = "SENSITIVE_MOOD_REASON", CreatedAt = utcNow.AddHours(-2) },
            new MoodEntry { ChildProfileId = childA.Id, Mood = "Great", CreatedAt = utcNow.AddDays(-1) }
        );

        var journalA = new JournalEntry
        {
            ChildProfileId = childA.Id,
            EntryDate = todayIst,
            BestPart = "SECRET_JOURNAL_BEST_PART",
            DifficultPart = "SECRET_JOURNAL_DIFFICULT",
            DayDescription = "SECRET_JOURNAL_DAY",
            HelpRequired = "SECRET_JOURNAL_HELP",
            CreatedAt = utcNow.AddHours(-1)
        };
        db.JournalEntries.Add(journalA);
        await db.SaveChangesAsync();

        db.JournalSentimentAnalyses.Add(new JournalSentimentAnalysis
        {
            JournalEntryId = journalA.Id,
            Sentiment = "Mixed",
            EmotionIndicators = "[\"Excitement\",\"Stress\"]",
            AIInsight = "Raw AI insight",
            AnalyzedAt = utcNow
        });

        var assessmentA = new Assessment
        {
            ChildProfileId = childA.Id,
            AssessmentDate = todayIst,
            Status = "Submitted",
            CreatedAt = utcNow.AddHours(-3)
        };
        db.Assessments.Add(assessmentA);
        await db.SaveChangesAsync();

        db.AIReports.Add(new AIReport
        {
            AssessmentId = assessmentA.Id,
            OverallPattern = "Positive",
            CategoryScoresJson = JsonSerializer.Serialize(new CategoryScoresDto { EmotionalWellbeing = 85, AcademicStress = 70 }),
            Summary = "Summary",
            Strengths = "Strength",
            AreasOfConcern = "Concern",
            Suggestions = "Suggestion",
            GeneratedAt = utcNow
        });

        db.ExerciseSessions.Add(new ExerciseSession
        {
            ChildProfileId = childA.Id,
            ExerciseType = "Breathing",
            DurationSeconds = 60,
            WasCompleted = true,
            CompletedAt = utcNow.AddMinutes(-30)
        });

        // Private chat & support notes & Child B record (must NEVER appear)
        db.ChatMessages.Add(new ChatMessage { ChildProfileId = childA.Id, ConversationId = "c1", Sender = "child", Message = "PRIVATE_CHAT_SECRET", CreatedAt = utcNow });
        db.ParentChatMessages.Add(new ParentChatMessage { ParentUserId = parentA.Id, ConversationId = "pc1", Sender = "parent", Message = "PRIVATE_PARENT_CHAT_SECRET", CreatedAt = utcNow });
        db.SupportRequests.Add(new SupportRequest { ChildProfileId = childA.Id, ChildUserId = childA.ChildUserId, ParentUserId = parentA.Id, Reason = "I feel upset.", Message = "PRIVATE_SUPPORT_SECRET", CreatedAt = utcNow });
        db.MoodEntries.Add(new MoodEntry { ChildProfileId = childB.Id, Mood = "Worried", CreatedAt = utcNow });
        await db.SaveChangesAsync();

        var service = new WellbeingEvidenceService(db);

        // Authorized parent A receives aggregated allowlisted evidence
        var safeDto = await service.BuildParentSafeEvidenceAsync(parentA.Id, childA.Id, utcNow);
        Assert.NotNull(safeDto);
        Assert.True(safeDto!.IsSufficientForPatterns);
        Assert.Equal(1, safeDto.MoodDistribution["Good"]);
        Assert.Equal(1, safeDto.MoodDistribution["Great"]);
        Assert.False(safeDto.MoodDistribution.ContainsKey("Worried")); // Child B isolated
        Assert.Equal(1, safeDto.JournalSentimentDistribution["Mixed"]);
        Assert.Equal(1, safeDto.EmotionIndicatorCounts["Excitement"]);
        Assert.Equal("Positive", safeDto.LatestAssessmentPattern);
        // R1: Unsupported numeric domain scores are no longer surfaced
        Assert.Null(safeDto.LatestAssessmentDomainSummary);
        Assert.Equal(1, safeDto.ActivityCompletionCounts["Breathing"]);

        // Verify NO raw journal, chat, or support secrets exist anywhere in serialized DTO
        var json = JsonSerializer.Serialize(safeDto);
        Assert.DoesNotContain("SECRET_JOURNAL_BEST_PART", json);
        Assert.DoesNotContain("SECRET_JOURNAL_DIFFICULT", json);
        Assert.DoesNotContain("SECRET_JOURNAL_DAY", json);
        Assert.DoesNotContain("SECRET_JOURNAL_HELP", json);
        Assert.DoesNotContain("SENSITIVE_MOOD_REASON", json);
        Assert.DoesNotContain("PRIVATE_CHAT_SECRET", json);
        Assert.DoesNotContain("PRIVATE_PARENT_CHAT_SECRET", json);
        Assert.DoesNotContain("PRIVATE_SUPPORT_SECRET", json);

        // Unauthorized parent B cannot build evidence for Child A
        var unauthorized = await service.BuildParentSafeEvidenceAsync(parentB.Id, childA.Id, utcNow);
        Assert.Null(unauthorized);
    }
}
