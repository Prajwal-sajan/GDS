using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JourneyOS.Api.Inventory;
using JourneyOS.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JourneyOS.Tests;

/// <summary>H-13: tenant onboarding (empty tenant + first owner via invite) and suspension (blocks API, login, sessions).</summary>
[Collection("gds")]
public sealed class TenantLifecycleTests(GdsFixture fx)
{
    private async Task<T> Svc<T>(Func<TenantAdminService, Task<T>> f)
    {
        using var scope = fx.Factory.Services.CreateScope();
        return await f(scope.ServiceProvider.GetRequiredService<TenantAdminService>());
    }

    [Fact]
    public async Task Onboard_owner_then_suspend_blocks_everything_and_resume_restores_login()
    {
        var code = "t" + Random.Shared.Next(100000, 999999);
        var phone = "98" + Random.Shared.Next(10000000, 99999999);
        var created = await Svc(s => s.CreateAsync(code, "Lifecycle Travels", Random.Shared.Next(100000, 900000), phone, "First Owner", "test"));

        // duplicate code refused; invalid code refused
        var dup = await Assert.ThrowsAsync<GdsException>(() => Svc(s => s.CreateAsync(code, "x", 1234567, "9811111111", "x", "test")));
        Assert.Equal("DUPLICATE", dup.Code);
        Assert.Equal("VALIDATION", (await Assert.ThrowsAsync<GdsException>(() => Svc(s => s.CreateAsync("Bad Code!", "x", 7654321, "9811111111", "x", "test")))).Code);

        // owner activates own password via the one-time invite and gets an empty, isolated tenant
        var anon = fx.Factory.CreateClient();
        const string pw = "lifecycle-pass-123";
        var act = await anon.PostAsJsonAsync("/api/auth/activate", new { tenant = code, phone, code = created.InviteCode, password = pw });
        Assert.True(act.IsSuccessStatusCode, await act.Content.ReadAsStringAsync());
        var token = (string)(await act.Content.ReadFromJsonAsync<JsonObject>())!["token"]!;
        var owner = fx.Factory.CreateClient();
        owner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var users = await owner.GetAsync("/api/admin/iam/users");
        Assert.True(users.IsSuccessStatusCode, await users.Content.ReadAsStringAsync());
        var usersBody = await users.Content.ReadAsStringAsync();
        Assert.Contains(phone, usersBody);
        Assert.DoesNotContain("9444444441", usersBody); // nothing of demo visible

        // suspend: open session revoked/blocked, login refused with the generic error, audit written
        var revoked = await Svc(s => s.SuspendAsync(code, "unpaid subscription", "test"));
        Assert.True(revoked >= 1);
        var blocked = await owner.GetAsync("/api/admin/iam/users");
        Assert.Contains(blocked.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
        var login = await anon.PostAsJsonAsync("/api/auth/login", new { tenant = code, phone, password = pw });
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.True(await fx.Sql(db => db.AuditLogs.IgnoreQueryFilters().AnyAsync(a => a.TenantId == created.TenantId && a.Action == "TENANT_SUSPEND")));

        // demo tenant unaffected
        Assert.True((await fx.Factory.Admin().GetAsync("/api/admin/iam/users")).IsSuccessStatusCode);

        // resume: login works again (old session stays revoked)
        await Svc(async s => { await s.ResumeAsync(code, "test"); return 0; });
        Assert.Equal(HttpStatusCode.Unauthorized, (await owner.GetAsync("/api/admin/iam/users")).StatusCode);
        var again = await anon.PostAsJsonAsync("/api/auth/login", new { tenant = code, phone, password = pw });
        Assert.True(again.IsSuccessStatusCode, await again.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Suspended_tenant_api_key_gets_tenant_suspended()
    {
        // the "other" tenant is reached through a configured API key (no session) → middleware must refuse it
        await Svc(s => s.SuspendAsync("other", "test suspension", "test"));
        try
        {
            var r = await fx.Factory.Admin(GdsFactory.OtherTenantKey).GetAsync("/api/admin/iam/users");
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Contains("TENANT_SUSPENDED", await r.Content.ReadAsStringAsync());
        }
        finally { await Svc(async s => { await s.ResumeAsync("other", "test"); return 0; }); }
        Assert.True((await fx.Factory.Admin(GdsFactory.OtherTenantKey).GetAsync("/api/admin/iam/users")).IsSuccessStatusCode);
    }
}
