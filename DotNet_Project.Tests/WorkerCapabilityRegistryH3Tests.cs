using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using DotNet_Project.Data;
using DotNet_Project.DTOs;
using DotNet_Project.Services.Capabilities;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace DotNet_Project.Tests;

[Collection("WebApp")]
public class WorkerCapabilityRegistryH3Tests(TestWebApplicationFactory factory)
{
    [Fact]
    public void Registry_QueryFiltersByRoleCategorySearchTag_AndHidesDisabled()
    {
        var disabled = new CapabilityDefinition
        {
            Id = "test.disabled",
            Name = "Disabled Cap",
            Category = CapabilityCategory.Profile,
            RiskLevel = CapabilityRiskLevel.ReadOnly,
            AllowedRoles = ["Child"],
            IsEnabled = false
        };
        var baseCaps = new CapabilityRegistry().GetAll().Append(disabled);
        var registry = new CapabilityRegistry(baseCaps);

        var childAll = registry.Query("Child");
        Assert.DoesNotContain(childAll, c => c.Id == "test.disabled");
        Assert.DoesNotContain(childAll, c => c.Id == "insights.get_weekly");
        Assert.Contains(childAll, c => c.Id == "journal.submit");
        Assert.Contains(childAll, c => c.Id == "navigation.open_journal");

        var parentInsights = registry.Query("Parent", category: CapabilityCategory.InsightsAndReports, search: "weekly");
        Assert.Single(parentInsights);
        Assert.Equal("insights.get_weekly", parentInsights.First().Id);

        var tagged = registry.Query("Parent", tag: "parent");
        Assert.All(tagged, c => Assert.Contains("Parent", c.AllowedRoles));
    }

    [Fact]
    public async Task WorkerCapabilitiesApi_EnforcesAuth_RoleIsolation_AndNoSpoofing()
    {
        // 1. Unauthenticated rejected
        var anonClient = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var unauthRes = await anonClient.GetAsync("/api/worker/capabilities");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthRes.StatusCode);

        // 2. Register Parent & create Child
        var parentClient = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var regPage = await (await parentClient.GetAsync("/Account/Register")).Content.ReadAsStringAsync();
        var regToken = Regex.Match(regPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        await parentClient.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = regToken,
            ["FullName"] = "H3 Parent",
            ["Email"] = $"h3_p_{Guid.NewGuid():N}@example.com",
            ["Password"] = "ParentPass1!",
            ["ConfirmPassword"] = "ParentPass1!"
        }));

        // Parent sees Parent capabilities, never Child-only journal.submit
        var parentCaps = await parentClient.GetFromJsonAsync<List<CapabilityDefinition>>("/api/worker/capabilities?role=Child");
        Assert.NotNull(parentCaps);
        Assert.Contains(parentCaps!, c => c.Id == "insights.get_weekly");
        Assert.DoesNotContain(parentCaps!, c => c.Id == "journal.submit");

        // Parent requesting Child-only capability by ID receives 404
        var parentGetChildCap = await parentClient.GetAsync("/api/worker/capabilities/journal.submit");
        Assert.Equal(HttpStatusCode.NotFound, parentGetChildCap.StatusCode);

        var parentCats = await parentClient.GetFromJsonAsync<List<CapabilityCategory>>("/api/worker/capabilities/categories");
        Assert.NotNull(parentCats);
        Assert.Contains(CapabilityCategory.ParentManagement, parentCats!);

        // 3. Create Child & verify Child isolation
        var addPage = await (await parentClient.GetAsync("/Parent/AddChild")).Content.ReadAsStringAsync();
        var addToken = Regex.Match(addPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        var childUser = $"h3_c_{Guid.NewGuid():N}"[..18];
        await parentClient.PostAsync("/Parent/AddChild", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = addToken,
            ["ChildName"] = "H3 Child",
            ["UserName"] = childUser,
            ["Password"] = "ChildPass1!",
            ["ConfirmPassword"] = "ChildPass1!",
            ["DateOfBirth"] = "2014-05-01"
        }));

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var u = db.Users.First(x => x.UserName == childUser);
            u.MustChangePassword = false;
            await db.SaveChangesAsync();
        }

        var childClient = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var loginPage = await (await childClient.GetAsync("/Account/Login")).Content.ReadAsStringAsync();
        var loginToken = Regex.Match(loginPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        await childClient.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = loginToken,
            ["UserNameOrEmail"] = childUser,
            ["Password"] = "ChildPass1!"
        }));

        // Child spoofing ?role=Parent still receives only Child capabilities
        var childCaps = await childClient.GetFromJsonAsync<List<CapabilityDefinition>>("/api/worker/capabilities?role=Parent");
        Assert.NotNull(childCaps);
        Assert.Contains(childCaps!, c => c.Id == "journal.submit");
        Assert.DoesNotContain(childCaps!, c => c.Id == "insights.get_weekly");
        Assert.DoesNotContain(childCaps!, c => c.Id == "parent.get_linked_children");

        // Child requesting Parent-only capability by ID receives 404
        var childGetParentCap = await childClient.GetAsync("/api/worker/capabilities/insights.get_weekly");
        Assert.Equal(HttpStatusCode.NotFound, childGetParentCap.StatusCode);
    }
}
