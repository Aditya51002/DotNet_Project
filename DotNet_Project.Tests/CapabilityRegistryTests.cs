using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services.Capabilities;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DotNet_Project.Tests;

[Collection("WebApp")]
public class CapabilityRegistryTests(TestWebApplicationFactory factory)
{
    [Fact]
    public void Registry_ContainsInitialCatalogue_AndRejectsDuplicates()
    {
        var registry = new CapabilityRegistry();
        Assert.True(registry.Exists("breathing.start"));
        Assert.True(registry.Exists("game.start"));
        Assert.True(registry.Exists("journal.draft"));
        Assert.True(registry.Exists("journal.submit"));
        Assert.True(registry.Exists("mood.record"));
        Assert.True(registry.Exists("assessment.start"));
        Assert.True(registry.Exists("activity.recommend"));
        Assert.False(registry.Exists("unknown.capability"));

        var journalSubmit = registry.Get("journal.submit")!;
        Assert.True(journalSubmit.RequiresConfirmation);
        Assert.Contains("Child", journalSubmit.AllowedRoles);
        Assert.DoesNotContain("Parent", journalSubmit.AllowedRoles);

        Assert.Throws<InvalidOperationException>(() => new CapabilityRegistry([journalSubmit, journalSubmit]));
    }

    [Fact]
    public void ParameterValidator_ValidatesTypesConstraintsEnumsAndRejectsUnknownKeys()
    {
        var registry = new CapabilityRegistry();
        var validator = new CapabilityParameterValidator();

        var moodCap = registry.Get("mood.record")!;
        Assert.True(validator.Validate(moodCap, JsonDocument.Parse("""{"mood":"Great"}""").RootElement).IsValid);
        Assert.False(validator.Validate(moodCap, JsonDocument.Parse("""{}""").RootElement).IsValid);
        Assert.False(validator.Validate(moodCap, JsonDocument.Parse("""{"mood":"InvalidMood"}""").RootElement).IsValid);
        Assert.False(validator.Validate(moodCap, JsonDocument.Parse("""{"mood":"Great","extraKey":1}""").RootElement).IsValid);

        var breathingCap = registry.Get("breathing.start")!;
        Assert.True(validator.Validate(breathingCap, JsonDocument.Parse("""{"style":"Box","durationMinutes":5}""").RootElement).IsValid);
        Assert.False(validator.Validate(breathingCap, JsonDocument.Parse("""{"durationMinutes":99}""").RootElement).IsValid);
    }

    [Fact]
    public async Task AuthorizationService_EnforcesDisabledRoleBuddyModeAndOwnership()
    {
        var (db, conn, parentA, childA, profileA) = await TestDbContextFactory.CreateSeededTestContextAsync();
        using var _ = conn;
        using var __ = db;

        var parentB = new ApplicationUser { Id = "cap-pb", UserName = "cap_pb@test.com", Email = "cap_pb@test.com", FullName = "Parent B" };
        var childB = new ApplicationUser { Id = "cap-cb", UserName = "cap_cb@test.com", Email = "cap_cb@test.com", FullName = "Child B" };
        db.Users.AddRange(parentB, childB);
        await db.SaveChangesAsync();
        var profileB = new ChildProfile { ChildUserId = childB.Id, ParentUserId = parentB.Id, ChildName = "Child B", DateOfBirth = new DateOnly(2015, 1, 1) };
        db.ChildProfiles.Add(profileB);
        await db.SaveChangesAsync();

        var registry = new CapabilityRegistry();
        var authSvc = new CapabilityAuthorizationService(db);

        var moodCap = registry.Get("mood.record")!;
        // Child A authorized for own mood
        var okChild = await authSvc.AuthorizeAsync(new CapabilityExecutionContext
        {
            UserId = childA.Id, Role = "Child", BuddyMode = VoiceModes.ChildBuddy, ChildProfileId = profileA.Id
        }, moodCap);
        Assert.True(okChild.IsAuthorized);

        // Child A denied when passing Child B's profileId
        var crossChild = await authSvc.AuthorizeAsync(new CapabilityExecutionContext
        {
            UserId = childA.Id, Role = "Child", BuddyMode = VoiceModes.ChildBuddy, ChildProfileId = profileB.Id
        }, moodCap);
        Assert.False(crossChild.IsAuthorized);
        Assert.Equal("OWNERSHIP_DENIED", crossChild.ErrorCode);

        // Parent A denied child-private capability
        var parentOnMood = await authSvc.AuthorizeAsync(new CapabilityExecutionContext
        {
            UserId = parentA.Id, Role = "Parent", BuddyMode = VoiceModes.ParentBuddy, ChildProfileId = profileA.Id
        }, moodCap);
        Assert.False(parentOnMood.IsAuthorized);
        Assert.Equal("ROLE_DENIED", parentOnMood.ErrorCode);

        // Parent A authorized for activity.recommend on own child, Parent B denied
        var recCap = registry.Get("activity.recommend")!;
        var okParent = await authSvc.AuthorizeAsync(new CapabilityExecutionContext
        {
            UserId = parentA.Id, Role = "Parent", BuddyMode = VoiceModes.ParentBuddy, ChildProfileId = profileA.Id
        }, recCap);
        Assert.True(okParent.IsAuthorized);

        var idorParent = await authSvc.AuthorizeAsync(new CapabilityExecutionContext
        {
            UserId = parentB.Id, Role = "Parent", BuddyMode = VoiceModes.ParentBuddy, ChildProfileId = profileA.Id
        }, recCap);
        Assert.False(idorParent.IsAuthorized);
        Assert.Equal("OWNERSHIP_DENIED", idorParent.ErrorCode);

        // Disabled capability never authorized
        var disabledCap = new CapabilityDefinition
        {
            Id = "disabled.cap",
            Name = "Disabled",
            Category = CapabilityCategory.WellbeingExercise,
            RiskLevel = CapabilityRiskLevel.Low,
            AllowedRoles = ["Child"],
            AllowedBuddyModes = [VoiceModes.ChildBuddy],
            IsEnabled = false
        };
        var disabledRes = await authSvc.AuthorizeAsync(new CapabilityExecutionContext
        {
            UserId = childA.Id, Role = "Child", BuddyMode = VoiceModes.ChildBuddy
        }, disabledCap);
        Assert.False(disabledRes.IsAuthorized);
        Assert.Equal("DISABLED", disabledRes.ErrorCode);
    }

    [Fact]
    public async Task CapabilitiesController_RequiresAuth_AndFiltersByRole()
    {
        var anon = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/capabilities")).StatusCode);

        var parentClient = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        await parentClient.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["FullName"] = "Cap Parent", ["Email"] = $"cap_{Guid.NewGuid():N}@test.com", ["Password"] = "ParentPass1!", ["ConfirmPassword"] = "ParentPass1!"
        }));

        var parentCaps = await parentClient.GetFromJsonAsync<List<CapabilityDefinition>>("/api/capabilities");
        Assert.NotNull(parentCaps);
        Assert.Contains(parentCaps!, c => c.Id == "activity.recommend");
        Assert.DoesNotContain(parentCaps!, c => c.Id == "journal.submit");
        Assert.Equal(HttpStatusCode.NotFound, (await parentClient.GetAsync("/api/capabilities/journal.submit")).StatusCode);
    }
}
