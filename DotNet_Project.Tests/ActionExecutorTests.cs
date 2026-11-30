using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services;
using DotNet_Project.Services.Capabilities;
using DotNet_Project.Services.Capabilities.Execution;
using DotNet_Project.Services.Capabilities.Handlers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DotNet_Project.Tests;

[Collection("WebApp")]
public class ActionExecutorTests(TestWebApplicationFactory factory)
{
    private static JsonElement Json(string raw) => JsonDocument.Parse(raw).RootElement;

    private async Task<(ApplicationUser Parent, ApplicationUser Child, ChildProfile Profile)> SeedFamilyAsync(
        ApplicationDbContext db)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var parent = new ApplicationUser
        {
            Id = $"parent-{suffix}",
            UserName = $"parent_{suffix}@test.com",
            Email = $"parent_{suffix}@test.com",
            FullName = "Test Parent"
        };
        var child = new ApplicationUser
        {
            Id = $"child-{suffix}",
            UserName = $"child_{suffix}@test.com",
            Email = $"child_{suffix}@test.com",
            FullName = "Test Child"
        };
        db.Users.AddRange(parent, child);
        await db.SaveChangesAsync();

        var profile = new ChildProfile
        {
            ChildName = "Test Child",
            DateOfBirth = new DateOnly(2015, 1, 1),
            ChildUserId = child.Id,
            ParentUserId = parent.Id
        };
        db.ChildProfiles.Add(profile);
        await db.SaveChangesAsync();

        return (parent, child, profile);
    }

    [Fact]
    public void ActionExecutor_RejectsDuplicateHandlerIds()
    {
        var registry = new CapabilityRegistry();
        var validator = new CapabilityParameterValidator();
        using var scope = factory.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<ICapabilityAuthorizationService>();

        Assert.Throws<InvalidOperationException>(() => new ActionExecutor(
            registry,
            validator,
            auth,
            [new BreathingStartHandler(), new BreathingStartHandler()]));
    }

    [Fact]
    public async Task Pipeline_EnforcesRegistryDisabledValidationAndAuthorization()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var (parent, child, _) = await SeedFamilyAsync(db);

        var disabledCap = new CapabilityDefinition
        {
            Id = "disabled.cap",
            Name = "Disabled Cap",
            Category = CapabilityCategory.WellbeingExercise,
            RiskLevel = CapabilityRiskLevel.Low,
            AllowedRoles = ["Child"],
            AllowedBuddyModes = [VoiceModes.ChildBuddy],
            IsEnabled = false
        };
        var baseRegistry = new CapabilityRegistry();
        var customRegistry = new CapabilityRegistry([.. baseRegistry.GetAll(), disabledCap]);
        var executor = new ActionExecutor(
            customRegistry,
            scope.ServiceProvider.GetRequiredService<ICapabilityParameterValidator>(),
            scope.ServiceProvider.GetRequiredService<ICapabilityAuthorizationService>(),
            scope.ServiceProvider.GetServices<ICapabilityHandler>());

        var childContext = new CapabilityExecutionContext
        {
            UserId = child.Id,
            Role = "Child",
            BuddyMode = VoiceModes.ChildBuddy,
            CorrelationId = "corr-1"
        };

        var unknown = await executor.ExecuteAsync(new CapabilityExecutionRequest
        {
            CapabilityId = "does.not.exist",
            Parameters = Json("{}")
        }, childContext);
        Assert.Equal(CapabilityExecutionStatus.Rejected, unknown.Status);
        Assert.Equal("CAPABILITY_NOT_FOUND", unknown.Error?.Code);

        var disabled = await executor.ExecuteAsync(new CapabilityExecutionRequest
        {
            CapabilityId = "disabled.cap",
            Parameters = Json("{}")
        }, childContext);
        Assert.Equal(CapabilityExecutionStatus.Rejected, disabled.Status);
        Assert.Equal("CAPABILITY_DISABLED", disabled.Error?.Code);

        var invalidParams = await executor.ExecuteAsync(new CapabilityExecutionRequest
        {
            CapabilityId = "mood.record",
            Parameters = Json("""{"mood":"InvalidMood"}""")
        }, childContext);
        Assert.Equal(CapabilityExecutionStatus.ValidationFailed, invalidParams.Status);
        Assert.Equal("VALIDATION_FAILED", invalidParams.Error?.Code);

        var parentDenied = await executor.ExecuteAsync(new CapabilityExecutionRequest
        {
            CapabilityId = "mood.record",
            Parameters = Json("""{"mood":"Great"}""")
        }, new CapabilityExecutionContext
        {
            UserId = parent.Id,
            Role = "Parent",
            BuddyMode = VoiceModes.ParentBuddy
        });
        Assert.Equal(CapabilityExecutionStatus.Rejected, parentDenied.Status);
        Assert.Equal("ROLE_DENIED", parentDenied.Error?.Code);
    }

    [Fact]
    public async Task CoreHandlers_ExecuteRealLogic_AndEnforceConfirmationAndPrivacy()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var executor = scope.ServiceProvider.GetRequiredService<IActionExecutor>();
        var (_, child, profile) = await SeedFamilyAsync(db);

        var ctx = new CapabilityExecutionContext
        {
            UserId = child.Id,
            Role = "Child",
            BuddyMode = VoiceModes.ChildBuddy,
            ChildProfileId = profile.Id,
            CorrelationId = "corr-handlers"
        };

        // 1. breathing.start -> started=true, completed=false
        var breathing = await executor.ExecuteAsync(new CapabilityExecutionRequest
        {
            CapabilityId = "breathing.start",
            Parameters = Json("""{"style":"Box","durationMinutes":4}""")
        }, ctx);
        Assert.Equal(CapabilityExecutionStatus.Completed, breathing.Status);
        Assert.Equal(true, breathing.Data!["started"]);
        Assert.Equal(false, breathing.Data["completed"]);

        // 2. game.start -> Grounding succeeds
        var game = await executor.ExecuteAsync(new CapabilityExecutionRequest
        {
            CapabilityId = "game.start",
            Parameters = Json("""{"gameType":"Grounding"}""")
        }, ctx);
        Assert.Equal(CapabilityExecutionStatus.Completed, game.Status);
        Assert.Equal("Grounding", game.Data!["gameType"]);

        // 3. mood.record -> persists MoodEntry via MoodService
        var mood = await executor.ExecuteAsync(new CapabilityExecutionRequest
        {
            CapabilityId = "mood.record",
            Parameters = Json("""{"mood":"Great","reason":"Had a fun art class"}""")
        }, ctx);
        Assert.Equal(CapabilityExecutionStatus.Completed, mood.Status);
        Assert.True(await db.MoodEntries.AnyAsync(m => m.ChildProfileId == profile.Id && m.Mood == "Great"));

        // 4. journal.draft -> never persists
        var draft = await executor.ExecuteAsync(new CapabilityExecutionRequest
        {
            CapabilityId = "journal.draft",
            Parameters = Json("""{"topic":"school","emotion":"Calm"}""")
        }, ctx);
        Assert.Equal(CapabilityExecutionStatus.Completed, draft.Status);
        Assert.Equal(false, draft.Data!["persisted"]);
        Assert.False(await db.JournalEntries.AnyAsync(j => j.ChildProfileId == profile.Id));

        // 5. journal.submit without confirmation -> NeedsConfirmation, no DB write
        var secretBestPart = "SECRET_BEST_PART_TEXT";
        var unconfirmed = await executor.ExecuteAsync(new CapabilityExecutionRequest
        {
            CapabilityId = "journal.submit",
            ConfirmedByUser = false,
            Parameters = Json($$"""{"bestPart":"{{secretBestPart}}","difficultPart":"Math quiz","dayDescription":"Mostly good"}""")
        }, ctx);
        Assert.Equal(CapabilityExecutionStatus.NeedsConfirmation, unconfirmed.Status);
        Assert.False(await db.JournalEntries.AnyAsync(j => j.ChildProfileId == profile.Id));

        // 6. journal.submit with confirmation -> persists, never echoes private text
        var confirmed = await executor.ExecuteAsync(new CapabilityExecutionRequest
        {
            CapabilityId = "journal.submit",
            ConfirmedByUser = true,
            Parameters = Json($$"""{"bestPart":"{{secretBestPart}}","difficultPart":"Math quiz","dayDescription":"Mostly good","emotion":"Calm"}""")
        }, ctx);
        Assert.Equal(CapabilityExecutionStatus.Completed, confirmed.Status);
        Assert.DoesNotContain(secretBestPart, confirmed.SpokenSummary);
        Assert.True(await db.JournalEntries.AnyAsync(j => j.ChildProfileId == profile.Id));

        // 7. Duplicate same-day journal.submit -> Rejected
        var duplicate = await executor.ExecuteAsync(new CapabilityExecutionRequest
        {
            CapabilityId = "journal.submit",
            ConfirmedByUser = true,
            Parameters = Json("""{"bestPart":"Another","difficultPart":"None","dayDescription":"Okay"}""")
        }, ctx);
        Assert.Equal(CapabilityExecutionStatus.Rejected, duplicate.Status);
        Assert.Equal("JOURNAL_ALREADY_EXISTS", duplicate.Error?.Code);
    }

    [Fact]
    public async Task ExecuteEndpoint_RequiresAuth_AndSupportsServiceTokenWithVoiceSession()
    {
        var anon = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var anonResp = await anon.PostAsJsonAsync("/api/capabilities/execute", new CapabilityExecutionRequest
        {
            CapabilityId = "breathing.start",
            Parameters = Json("""{}""")
        });
        Assert.Equal(HttpStatusCode.Unauthorized, anonResp.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var (_, child, profile) = await SeedFamilyAsync(db);

        var session = new VoiceSession
        {
            SessionId = $"vs-{Guid.NewGuid():N}",
            LiveKitRoomName = $"room-{Guid.NewGuid():N}",
            UserId = child.Id,
            VoiceMode = VoiceModes.ChildBuddy,
            ChildProfileId = profile.Id,
            Status = "Active"
        };
        db.VoiceSessions.Add(session);
        await db.SaveChangesAsync();

        var serviceToken = config["LiveKit:ServiceToken"] ?? config["MINDCARE_SERVICE_TOKEN"];
        if (!string.IsNullOrWhiteSpace(serviceToken))
        {
            var svcClient = factory.CreateClient();
            svcClient.DefaultRequestHeaders.Add("X-MindCare-Service-Token", serviceToken);

            var resp = await svcClient.PostAsJsonAsync("/api/capabilities/execute", new CapabilityExecutionRequest
            {
                CapabilityId = "breathing.start",
                SessionId = session.SessionId,
                CorrelationId = "http-corr-1",
                Parameters = Json("""{"style":"Gentle","durationMinutes":2}""")
            });
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var body = await resp.Content.ReadFromJsonAsync<CapabilityExecutionResult>();
            Assert.NotNull(body);
            Assert.Equal(CapabilityExecutionStatus.Completed, body!.Status);
            Assert.Equal("http-corr-1", body.CorrelationId);
        }
    }
}
