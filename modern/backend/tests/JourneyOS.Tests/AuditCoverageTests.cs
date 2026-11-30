using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;

namespace JourneyOS.Tests;

/// <summary>H-05: every successful mutating admin call leaves exactly the audit trail it should — a domain row when the
/// handler writes one, otherwise the generic HTTP_* safety-net row. Failed calls leave nothing.</summary>
[Collection("gds")]
public sealed class AuditCoverageTests(GdsFixture fx)
{
    private Task<int> Count(string action, string entityId) =>
        fx.Sql(db => db.AuditLogs.CountAsync(a => a.Action == action && a.EntityId == entityId));

    [Fact]
    public async Task Unaudited_handler_gets_safety_net_row_with_actor_and_route()
    {
        var phone = await fx.Sql(db => db.Customers.Select(c => c.Phone).FirstAsync());
        const string pattern = "/api/admin/crm/customers/{phone}/notes";
        var before = await Count("HTTP_POST", pattern);

        var r = await fx.Factory.Admin().PostAsJsonAsync($"/api/admin/crm/customers/{phone}/notes", new { text = "audit coverage probe" });
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());

        Assert.Equal(before + 1, await Count("HTTP_POST", pattern));
        var row = await fx.Sql(db => db.AuditLogs.Where(a => a.Action == "HTTP_POST" && a.EntityId == pattern).OrderByDescending(a => a.Id).FirstAsync());
        Assert.False(string.IsNullOrWhiteSpace(row.Actor));
        Assert.Contains(phone, row.DataJson);
        Assert.DoesNotContain("audit coverage probe", row.DataJson); // bodies are never copied into the audit trail
    }

    [Fact]
    public async Task Domain_audited_handler_is_not_double_logged()
    {
        var code = "AUD" + Random.Shared.Next(100000, 999999);
        var r = await fx.Factory.Admin().PostAsJsonAsync("/api/admin/coupons", new { code, discount_value = 10, discount_type = "flat" });
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        Assert.Equal(1, await Count("COUPON_CREATE", code));
        Assert.Equal(0, await fx.Sql(db => db.AuditLogs.CountAsync(a => a.Action == "HTTP_POST" && a.EntityId == "/api/admin/coupons")));
    }

    [Fact]
    public async Task Failed_mutation_leaves_no_audit_row()
    {
        const string pattern = "/api/admin/crm/customers/{phone}/notes";
        var before = await Count("HTTP_POST", pattern);
        var r = await fx.Factory.Admin().PostAsJsonAsync("/api/admin/crm/customers/0000000000/notes", new { text = "x" });
        Assert.False(r.IsSuccessStatusCode);
        Assert.Equal(before, await Count("HTTP_POST", pattern));
    }
}
