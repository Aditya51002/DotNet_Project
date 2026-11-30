using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using DotNet_Project.DTOs;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace DotNet_Project.Tests;

[Collection("WebApp")]
public class VoiceBuddyE2ETests(TestWebApplicationFactory factory)
{
    private WebApplicationFactory<Program> ConfiguredFactory() =>
        factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, cfg) =>
        {
            cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LiveKit:Url"] = "ws://127.0.0.1:7880",
                ["LiveKit:ApiKey"] = "e2e-lk-key",
                ["LiveKit:ApiSecret"] = "e2e-lk-secret-which-is-long-enough-for-hs256",
                ["LiveKit:TokenTtlMinutes"] = "10",
                ["LiveKit:ServiceToken"] = "e2e-python-service-token"
            });
        }));

    [Fact]
    public async Task ChildAndParentVoiceBuddy_FullWorkflow_HealthCheck_AndNoSecretsInHtml()
    {
        using var appFactory = ConfiguredFactory();
        var parentClient = appFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var childClient = appFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var svcClient = appFactory.CreateClient();
        svcClient.DefaultRequestHeaders.Add("X-MindCare-Service-Token", "e2e-python-service-token");

        // Health endpoint
        var healthRes = await appFactory.CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, healthRes.StatusCode);
        var healthJson = await healthRes.Content.ReadAsStringAsync();
        Assert.Contains("activeVoiceSessions", healthJson);
        Assert.DoesNotContain("e2e-lk-secret", healthJson);

        // Register Parent & create Child
        await parentClient.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["FullName"] = "E2E Voice Parent", ["Email"] = $"e2e_vp_{Guid.NewGuid():N}@test.com", ["Password"] = "ParentPass1!", ["ConfirmPassword"] = "ParentPass1!"
        }));
        var addRes = await parentClient.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["ChildName"] = "E2E Voice Child", ["DateOfBirth"] = "2015-05-12"
        }));
        var credHtml = await addRes.Content.ReadAsStringAsync();
        var childUsername = Regex.Match(credHtml, @"id=""credChildId""[^>]*>([^<]+)<").Groups[1].Value.Trim();
        var tempPwd = WebUtility.HtmlDecode(Regex.Match(credHtml, @"id=""credTempPassword""[^>]*>([^<]+)<").Groups[1].Value.Trim());

        await childClient.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserNameOrEmail"] = childUsername, ["Password"] = tempPwd
        }));
        await childClient.PostAsync("/Account/ChangePassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["CurrentPassword"] = tempPwd, ["NewPassword"] = "ChildE2E1!", ["ConfirmNewPassword"] = "ChildE2E1!"
        }));

        // 1. Child opens /Child/VoiceBuddy (no secrets in HTML, role-isolated)
        var childPage = await childClient.GetAsync("/Child/VoiceBuddy");
        Assert.Equal(HttpStatusCode.OK, childPage.StatusCode);
        var childHtml = await childPage.Content.ReadAsStringAsync();
        Assert.Contains("data-voice-mode=\"ChildBuddy\"", childHtml);
        Assert.Contains("Switch to Text Buddy", childHtml);
        Assert.DoesNotContain("e2e-lk-secret", childHtml);
        Assert.DoesNotContain("e2e-python-service-token", childHtml);

        // Role enforcement: Child cannot open /Parent/VoiceBuddy
        var childOnParent = await childClient.GetAsync("/Parent/VoiceBuddy");
        Assert.True(childOnParent.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect || childOnParent.RequestMessage!.RequestUri!.AbsolutePath.Contains("AccessDenied"));

        // 2. Child starts voice session, exchanges turns, ends session, verifies persistence in /api/chat/history
        var childSess = await (await childClient.PostAsJsonAsync("/api/voice/session", new VoiceSessionRequest
        {
            VoiceMode = VoiceModes.ChildBuddy, PreferredLanguage = VoiceLanguages.Hindi
        })).Content.ReadFromJsonAsync<VoiceSessionResponse>();
        Assert.NotNull(childSess);

        await svcClient.PostAsJsonAsync("/api/voice/messages", new VoiceMessageRequest
        {
            SessionId = childSess!.SessionId, ClientMessageId = "c1", Sender = "user", Message = "मुझे आज अच्छा लग रहा है"
        });
        await svcClient.PostAsJsonAsync("/api/voice/messages", new VoiceMessageRequest
        {
            SessionId = childSess.SessionId, ClientMessageId = "c2", Sender = "assistant", Message = "यह सुनकर बहुत अच्छा लगा!"
        });
        await svcClient.PostAsJsonAsync("/api/voice/end-session", new VoiceSessionEndRequest
        {
            SessionId = childSess.SessionId, Status = VoiceSessionStatuses.Completed, DurationSeconds = 25
        });

        var childHistory = await childClient.GetFromJsonAsync<ChatHistoryResponse>($"/api/chat/history/{childSess.ConversationId}");
        Assert.NotNull(childHistory);
        Assert.Equal(2, childHistory!.Messages.Count);

        // 3. Parent opens /Parent/VoiceBuddy, runs ParentBuddy voice workflow, verifies isolation
        var parentPage = await parentClient.GetAsync("/Parent/VoiceBuddy");
        Assert.Equal(HttpStatusCode.OK, parentPage.StatusCode);
        var parentHtml = await parentPage.Content.ReadAsStringAsync();
        Assert.Contains("data-voice-mode=\"ParentBuddy\"", parentHtml);
        Assert.Contains("E2E Voice Child", parentHtml);
        Assert.DoesNotContain("e2e-lk-secret", parentHtml);

        var parentSess = await (await parentClient.PostAsJsonAsync("/api/voice/session", new VoiceSessionRequest
        {
            VoiceMode = VoiceModes.ParentBuddy, PreferredLanguage = VoiceLanguages.English
        })).Content.ReadFromJsonAsync<VoiceSessionResponse>();
        Assert.NotNull(parentSess);

        await svcClient.PostAsJsonAsync("/api/voice/messages", new VoiceMessageRequest
        {
            SessionId = parentSess!.SessionId, ClientMessageId = "p1", Sender = "user", Message = "How can I build a calm bedtime routine?"
        });
        await svcClient.PostAsJsonAsync("/api/voice/end-session", new VoiceSessionEndRequest
        {
            SessionId = parentSess.SessionId, Status = VoiceSessionStatuses.Completed, DurationSeconds = 18
        });

        var parentHistory = await parentClient.GetFromJsonAsync<ChatHistoryResponse>($"/api/parent-buddy/history/{parentSess.ConversationId}");
        Assert.NotNull(parentHistory);
        Assert.Single(parentHistory!.Messages);
        Assert.DoesNotContain(parentHistory.Messages, m => m.Message.Contains("मुझे आज अच्छा लग रहा है"));
    }
}
