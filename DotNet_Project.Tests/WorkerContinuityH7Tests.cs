using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DotNet_Project.Tests;

[Collection("WebApp")]
public class WorkerContinuityH7Tests(TestWebApplicationFactory factory)
{
    private static string ExtractAntiforgery(string html) =>
        Regex.Match(html, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;

    [Fact]
    public async Task H7_GlobalConversationContinuity_EndConversation_AndParentWeeklyReport()
    {
        var parentClient = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var regHtml = await (await parentClient.GetAsync("/Account/Register")).Content.ReadAsStringAsync();
        var parentEmail = $"h7_p_{Guid.NewGuid():N}@test.com";
        await parentClient.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractAntiforgery(regHtml),
            ["FullName"] = "H7 Parent",
            ["Email"] = parentEmail,
            ["Password"] = "ParentPass1!",
            ["ConfirmPassword"] = "ParentPass1!"
        }));

        var addHtml = await (await parentClient.GetAsync("/Parent/AddChild")).Content.ReadAsStringAsync();
        var childUser = $"h7_c_{Guid.NewGuid():N}"[..18];
        await parentClient.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractAntiforgery(addHtml),
            ["ChildName"] = "Shreyansh",
            ["UserName"] = childUser,
            ["Password"] = "ChildPass1!",
            ["ConfirmPassword"] = "ChildPass1!",
            ["DateOfBirth"] = "2014-05-01"
        }));

        string parentId;
        int childProfileId;
        var convId = $"pconv-h7-{Guid.NewGuid():N}";
        var voiceSid = $"vsess-h7-{Guid.NewGuid():N}";
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var parent = await db.Users.FirstAsync(u => u.Email == parentEmail);
            var child = await db.Users.FirstAsync(u => u.UserName == childUser);
            parentId = parent.Id;
            childProfileId = (await db.ChildProfiles.FirstAsync(c => c.ChildUserId == child.Id)).Id;

            db.ParentChatMessages.Add(new ParentChatMessage
            {
                ParentUserId = parentId,
                ConversationId = convId,
                Sender = "parent",
                Message = "Show weekly insights of Shreyansh",
                CreatedAt = DateTime.UtcNow.AddMinutes(-2)
            });
            db.ParentChatMessages.Add(new ParentChatMessage
            {
                ParentUserId = parentId,
                ConversationId = convId,
                Sender = "buddy",
                Message = "Here is the weekly summary.",
                CreatedAt = DateTime.UtcNow.AddMinutes(-1)
            });
            db.VoiceSessions.Add(new VoiceSession
            {
                SessionId = voiceSid,
                UserId = parentId,
                ChildProfileId = childProfileId,
                VoiceMode = VoiceModes.ParentBuddy,
                ConversationId = convId,
                Status = "Active",
                StartedAt = DateTime.UtcNow.AddMinutes(-2)
            });
            db.MoodEntries.Add(new MoodEntry
            {
                ChildProfileId = childProfileId,
                Mood = "Great",
                Reason = "Played football",
                CreatedAt = DateTime.UtcNow.AddMinutes(-10)
            });
            await db.SaveChangesAsync();
        }

        // 1. Active conversation restores across navigation/refresh without creating a new one
        var dashHtml = await (await parentClient.GetAsync("/Parent/Index")).Content.ReadAsStringAsync();
        Assert.Contains("floatingBuddyEndConvBtn", dashHtml);
        parentClient.DefaultRequestHeaders.Add("RequestVerificationToken", ExtractAntiforgery(dashHtml));

        var activeRes = await parentClient.GetAsync("/api/worker/buddy/active-conversation");
        Assert.Equal(HttpStatusCode.OK, activeRes.StatusCode);
        var activeJson = await activeRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(activeJson.GetProperty("hasActive").GetBoolean());
        Assert.Equal(convId, activeJson.GetProperty("conversationId").GetString());
        Assert.Equal(voiceSid, activeJson.GetProperty("activeVoiceSessionId").GetString());
        Assert.Equal(2, activeJson.GetProperty("messages").GetArrayLength());

        // 2. Parent retrieves actual weekly report by childName via H4 WorkerActionsController
        var reportRes = await parentClient.PostAsJsonAsync("/api/worker/actions/execute", new WorkerActionExecuteRequest
        {
            TaskId = "t-h7-rep",
            StepId = "s-1",
            CapabilityId = "insights.get_weekly",
            IdempotencyKey = "t-h7-rep:s-1",
            Input = JsonDocument.Parse("{\"childName\":\"Shreyansh\"}").RootElement
        });
        Assert.Equal(HttpStatusCode.OK, reportRes.StatusCode);
        var reportBody = await reportRes.Content.ReadFromJsonAsync<WorkerActionExecutionResponse>();
        Assert.Equal(WorkerActionStatus.Succeeded, reportBody!.Status);
        Assert.Contains("Shreyansh", reportBody.Summary);

        // 3. Explicit End Conversation terminates VoiceSession and yields a new ConversationId
        var endRes = await parentClient.PostAsJsonAsync("/api/worker/buddy/end-conversation", new WorkerEndConversationRequest
        {
            ConversationId = convId,
            SessionId = voiceSid
        });
        Assert.Equal(HttpStatusCode.OK, endRes.StatusCode);
        var endJson = await endRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(endJson.GetProperty("ended").GetBoolean());
        Assert.NotEqual(convId, endJson.GetProperty("nextConversationId").GetString());

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var vs = await db.VoiceSessions.FirstAsync(v => v.SessionId == voiceSid);
            Assert.Equal("Completed", vs.Status);
            Assert.NotNull(vs.EndedAt);
        }

        // 4. Verify beforeunload in floating-buddy.js and voice-buddy.js does not call end-session
        var floatingJs = await (await parentClient.GetAsync("/js/floating-buddy.js")).Content.ReadAsStringAsync();
        var voiceJs = await (await parentClient.GetAsync("/js/voice-buddy.js")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("notifyVoiceEnd('Interrupted', true)", floatingJs);
        Assert.DoesNotContain("notifyEndSession('Interrupted', true)", voiceJs);
    }
}
