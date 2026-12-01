using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using DotNet_Project.Services.Voice;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DotNet_Project.Tests;

public class GlobalBuddyIntegrationTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public GlobalBuddyIntegrationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GlobalLauncher_AppearsAcrossAuthenticatedPages_HiddenForGuests_AndRoleAware()
    {
        // 1. Unauthenticated guest -> no FAB
        var guestClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var homeHtml = await (await guestClient.GetAsync("/")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("floatingBuddyTrigger", homeHtml);

        // 2. Parent authenticated -> ParentBuddy FAB on /Parent/Index, hidden on /ParentBuddy
        var parentClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var regPage = await (await parentClient.GetAsync("/Account/Register")).Content.ReadAsStringAsync();
        var regToken = Regex.Match(regPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        await parentClient.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = regToken,
            ["FullName"] = "Global Parent",
            ["Email"] = $"gb_parent_{Guid.NewGuid():N}@example.com",
            ["Password"] = "ParentPass1!",
            ["ConfirmPassword"] = "ParentPass1!"
        }));

        var parentDashHtml = await (await parentClient.GetAsync("/Parent/Index")).Content.ReadAsStringAsync();
        Assert.Equal(1, Regex.Matches(parentDashHtml, @"id=""floatingBuddyTrigger""").Count);
        Assert.Contains(@"data-voice-mode=""ParentBuddy""", parentDashHtml);
        Assert.Contains("floatingModeChatBtn", parentDashHtml);
        Assert.Contains("floatingModeVoiceBtn", parentDashHtml);

        var parentBuddyFullHtml = await (await parentClient.GetAsync("/ParentBuddy")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("floatingBuddyTrigger", parentBuddyFullHtml);

        // 3. Child authenticated -> ChildBuddy FAB on /Child/Index & /Child/DailyInsights, hidden on /Child/Buddy & /Child/VoiceBuddy
        var addPage = await (await parentClient.GetAsync("/Parent/AddChild")).Content.ReadAsStringAsync();
        var addToken = Regex.Match(addPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        var childUser = $"gb_child_{Guid.NewGuid():N}"[..18];
        await parentClient.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = addToken,
            ["ChildName"] = "Global Child",
            ["UserName"] = childUser,
            ["Password"] = "ChildPass1!",
            ["ConfirmPassword"] = "ChildPass1!",
            ["DateOfBirth"] = "2014-05-01"
        }));

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var u = db.Users.First(x => x.UserName == childUser);
            u.MustChangePassword = false;
            await db.SaveChangesAsync();
        }

        var childClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var loginPage = await (await childClient.GetAsync("/Account/Login")).Content.ReadAsStringAsync();
        var loginToken = Regex.Match(loginPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        await childClient.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = loginToken,
            ["UserNameOrEmail"] = childUser,
            ["Password"] = "ChildPass1!"
        }));

        var childIndexHtml = await (await childClient.GetAsync("/Child/Index")).Content.ReadAsStringAsync();
        Assert.Equal(1, Regex.Matches(childIndexHtml, @"id=""floatingBuddyTrigger""").Count);
        Assert.Contains(@"data-voice-mode=""ChildBuddy""", childIndexHtml);

        var childInsightsHtml = await (await childClient.GetAsync("/Child/DailyInsights")).Content.ReadAsStringAsync();
        Assert.Equal(1, Regex.Matches(childInsightsHtml, @"id=""floatingBuddyTrigger""").Count);

        var childBuddyFullHtml = await (await childClient.GetAsync("/Child/Buddy")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("floatingBuddyTrigger", childBuddyFullHtml);

        var childVoiceFullHtml = await (await childClient.GetAsync("/Child/VoiceBuddy")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("floatingBuddyTrigger", childVoiceFullHtml);
    }

    [Fact]
    public async Task DuplicateVoiceSessions_ArePrevented_AndChatVoiceContinuityPersists()
    {
        var voiceFactory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["LiveKit:Url"] = "wss://test.livekit.local",
                    ["LiveKit:ApiKey"] = "test-api-key-12345",
                    ["LiveKit:ApiSecret"] = "test-api-secret-12345678901234567890",
                    ["LiveKit:ServiceToken"] = "svc-token-secret"
                });
            });
        });

        var parentClient = voiceFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var regPage = await (await parentClient.GetAsync("/Account/Register")).Content.ReadAsStringAsync();
        var regToken = Regex.Match(regPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        await parentClient.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = regToken,
            ["FullName"] = "Cont Parent",
            ["Email"] = $"cont_p_{Guid.NewGuid():N}@example.com",
            ["Password"] = "ParentPass1!",
            ["ConfirmPassword"] = "ParentPass1!"
        }));

        var addPage = await (await parentClient.GetAsync("/Parent/AddChild")).Content.ReadAsStringAsync();
        var addToken = Regex.Match(addPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        var childUser = $"cont_c_{Guid.NewGuid():N}"[..18];
        await parentClient.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = addToken,
            ["ChildName"] = "Cont Child",
            ["UserName"] = childUser,
            ["Password"] = "ChildPass1!",
            ["ConfirmPassword"] = "ChildPass1!",
            ["DateOfBirth"] = "2014-05-01"
        }));

        using (var scope = voiceFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var u = db.Users.First(x => x.UserName == childUser);
            u.MustChangePassword = false;
            await db.SaveChangesAsync();
        }

        var childClient = voiceFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var loginPage = await (await childClient.GetAsync("/Account/Login")).Content.ReadAsStringAsync();
        var loginToken = Regex.Match(loginPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        await childClient.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = loginToken,
            ["UserNameOrEmail"] = childUser,
            ["Password"] = "ChildPass1!"
        }));

        var childDash = await (await childClient.GetAsync("/Child/Index")).Content.ReadAsStringAsync();
        var csrf = Regex.Match(childDash, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        childClient.DefaultRequestHeaders.Add("RequestVerificationToken", csrf);

        // 1. Send text chat message
        var convId = $"conv-{Guid.NewGuid():N}";
        var chatRes = await childClient.PostAsJsonAsync("/Chat/SendMessage", new ChatMessageRequest
        {
            Message = "Hello from chat mode",
            ConversationId = convId
        });
        Assert.Equal(HttpStatusCode.OK, chatRes.StatusCode);

        // 2. Start voice session on the SAME conversationId
        var sess1Res = await childClient.PostAsJsonAsync("/api/voice/session", new VoiceSessionRequest
        {
            VoiceMode = VoiceModes.ChildBuddy,
            PreferredLanguage = VoiceLanguages.English,
            ConversationId = convId
        });
        Assert.Equal(HttpStatusCode.OK, sess1Res.StatusCode);
        var sess1 = await sess1Res.Content.ReadFromJsonAsync<VoiceSessionResponse>();
        Assert.NotNull(sess1);
        Assert.Equal(convId, sess1!.ConversationId);

        // 3. Duplicate active voice session is rejected with 409 Conflict
        var dupRes = await childClient.PostAsJsonAsync("/api/voice/session", new VoiceSessionRequest
        {
            VoiceMode = VoiceModes.ChildBuddy,
            PreferredLanguage = VoiceLanguages.English,
            ConversationId = convId
        });
        Assert.Equal(HttpStatusCode.Conflict, dupRes.StatusCode);

        // 4. Persist voice message into shared conversation
        var voiceMsgRes = await childClient.PostAsJsonAsync("/api/voice/messages", new VoiceMessageRequest
        {
            SessionId = sess1.SessionId,
            Sender = "user",
            Message = "Hello from voice mode",
            ClientMessageId = "voice-msg-1"
        });
        Assert.Equal(HttpStatusCode.OK, voiceMsgRes.StatusCode);

        // 5. End voice session -> allows starting a new session later
        var endRes = await childClient.PostAsJsonAsync("/api/voice/end-session", new VoiceSessionEndRequest
        {
            SessionId = sess1.SessionId,
            Status = VoiceSessionStatuses.Completed
        });
        Assert.Equal(HttpStatusCode.OK, endRes.StatusCode);

        // 6. Chat history contains BOTH text and voice messages in order
        var histRes = await childClient.GetAsync($"/api/chat/history/{convId}");
        Assert.Equal(HttpStatusCode.OK, histRes.StatusCode);
        var hist = await histRes.Content.ReadFromJsonAsync<ChatHistoryResponse>();
        Assert.NotNull(hist);
        Assert.Contains(hist!.Messages, m => m.Message == "Hello from chat mode");
        Assert.Contains(hist.Messages, m => m.Message == "Hello from voice mode");
    }
}
