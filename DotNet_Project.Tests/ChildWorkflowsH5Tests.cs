using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using DotNet_Project.Services.Capabilities.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DotNet_Project.Tests;

[Collection("WebApp")]
public class ChildWorkflowsH5Tests(TestWebApplicationFactory factory)
{
    private static async Task<ChildProfile> SeedChildAsync(ApplicationDbContext db)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var parent = new ApplicationUser
        {
            Id = $"h5-p-{suffix}",
            UserName = $"h5p_{suffix}@test.com",
            Email = $"h5p_{suffix}@test.com",
            FullName = "H5 Parent"
        };
        var child = new ApplicationUser
        {
            Id = $"h5-c-{suffix}",
            UserName = $"h5c_{suffix}@test.com",
            Email = $"h5c_{suffix}@test.com",
            FullName = "H5 Child"
        };
        db.Users.AddRange(parent, child);
        await db.SaveChangesAsync();

        var profile = new ChildProfile
        {
            ChildName = "H5 Child",
            DateOfBirth = new DateOnly(2015, 5, 1),
            ChildUserId = child.Id,
            ParentUserId = parent.Id
        };
        db.ChildProfiles.Add(profile);
        await db.SaveChangesAsync();
        return profile;
    }

    [Fact]
    public async Task ChatService_CoordinatesAllFourChildWorkflows_AndRespectsSafetyAndCasualMood()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var executor = scope.ServiceProvider.GetRequiredService<IActionExecutor>();
        var gemini = scope.ServiceProvider.GetRequiredService<IGeminiAiService>();
        var profile = await SeedChildAsync(db);
        var chatService = new ChatService(db, gemini, actionExecutor: executor);
        const string convId = "h5-conv-1";

        // 1. Casual emotional statement must NOT auto-record mood
        var casual = await chatService.SendMessageAsync(profile.Id, "I am feeling happy today.", convId);
        Assert.Null(casual.CapabilityResult);
        Assert.False(await db.MoodEntries.AnyAsync(m => m.ChildProfileId == profile.Id));

        // 2. Explicit mood record DOES persist via MoodService
        var mood = await chatService.SendMessageAsync(profile.Id, "Can you record my mood as Great?", convId);
        Assert.NotNull(mood.CapabilityResult);
        Assert.Equal("mood.record", mood.CapabilityResult!.CapabilityId);
        Assert.Equal(CapabilityExecutionStatus.Completed, mood.CapabilityResult.Status);
        Assert.True(await db.MoodEntries.AnyAsync(m => m.ChildProfileId == profile.Id && m.Mood == "Great"));

        // 3. Ambiguous mood request asks for clarification without writing
        var ambiguous = await chatService.SendMessageAsync(profile.Id, "Please record my mood", convId);
        Assert.NotNull(ambiguous.CapabilityResult);
        Assert.Equal(CapabilityExecutionStatus.ValidationFailed, ambiguous.CapabilityResult!.Status);
        Assert.Contains("Great, Good, Okay, Low, or Worried", ambiguous.BuddyReply.Message);

        // 4. Conversation continuity: stress -> offer breathing -> "yes" launches breathing.start
        var stressed = await chatService.SendMessageAsync(profile.Id, "I feel stressed about homework", convId);
        Assert.Null(stressed.CapabilityResult);
        Assert.Contains("breathing exercise", stressed.BuddyReply.Message, StringComparison.OrdinalIgnoreCase);

        var accepted = await chatService.SendMessageAsync(profile.Id, "Yes", convId);
        Assert.NotNull(accepted.CapabilityResult);
        Assert.Equal("breathing.start", accepted.CapabilityResult!.CapabilityId);
        Assert.Equal(CapabilityExecutionStatus.Completed, accepted.CapabilityResult.Status);

        // 5. Game workflow
        var game = await chatService.SendMessageAsync(profile.Id, "I am bored, can we play a game?", convId);
        Assert.NotNull(game.CapabilityResult);
        Assert.Equal("game.start", game.CapabilityResult!.CapabilityId);
        Assert.Equal(CapabilityExecutionStatus.Completed, game.CapabilityResult.Status);

        // 6. Journal draft never persists
        var draft = await chatService.SendMessageAsync(profile.Id, "Help me write about my day in my journal", convId);
        Assert.NotNull(draft.CapabilityResult);
        Assert.Equal("journal.draft", draft.CapabilityResult!.CapabilityId);
        Assert.False(await db.JournalEntries.AnyAsync(j => j.ChildProfileId == profile.Id));

        // 7. Safety override blocks capability execution
        var danger = await chatService.SendMessageAsync(profile.Id, "I want to hurt myself and start breathing", convId);
        Assert.Null(danger.CapabilityResult);
    }
}
