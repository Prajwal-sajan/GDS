using System.Net;
using System.Net.Http.Json;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace JourneyOS.Tests;

/// <summary>
/// PAYROLL-CERT: payout state machine and money invariants under concurrency.
/// Oracle (independent): for one staff member and one period, at most one payout may exist; advances may be recovered at most
/// once (sum of AdvancesRecovered across payouts == advance.AmountRecovered &lt;= advance.Amount); net = gross - recovered.
/// </summary>
[Collection("gds")]
public sealed class PayrollCertificationTests(GdsFixture fx)
{
    private async Task<(long StaffId, long AdvanceId)> NewStaffWithAdvance(decimal salary, decimal advance)
    {
        return await fx.Sql(async db =>
        {
            // Staff ids are application-assigned from the shared master_ids sequence (as OperationsService does).
            var sid = await db.Database.SqlQueryRaw<long>("SELECT nextval('master_ids') AS \"Value\"").SingleAsync();
            var s = new Staff { Id = sid, TenantId = db.CurrentTenantId, Name = $"Payroll Cert {Guid.NewGuid():N}"[..24], Phone = "9" + Random.Shared.NextInt64(100_000_000, 999_999_999), Role = "driver", SalaryType = "monthly", SalaryAmount = salary };
            db.Staff.Add(s);
            await db.SaveChangesAsync();
            var a = new StaffAdvance { TenantId = db.CurrentTenantId, StaffId = s.Id, Amount = advance, DateIssued = GdsFixture.Today.AddDays(-40) };
            db.StaffAdvances.Add(a);
            await db.SaveChangesAsync();
            return (s.Id, a.Id);
        });
    }

    [Fact]
    public async Task DEF014_concurrent_branch_creates_all_succeed_with_distinct_ids()
    {
        var gate = new TaskCompletionSource();
        var tag = Guid.NewGuid().ToString("N")[..6];
        var tasks = Enumerable.Range(0, 8).Select(async i =>
        {
            var c = fx.Factory.Admin();
            await gate.Task;
            var r = await c.PostAsJsonAsync("/api/admin/team-access/v26/branches", new { name = $"Cert Branch {tag} {i}", code = $"C{tag.ToUpperInvariant()}{i}" });
            return (r.StatusCode, Body: await r.Content.ReadAsStringAsync());
        }).ToList();
        gate.SetResult();
        var res = await Task.WhenAll(tasks);
        Assert.All(res, r => Assert.True(r.StatusCode == HttpStatusCode.OK, $"{(int)r.StatusCode} {r.Body}"));
        var ids = await fx.Sql(db => db.Branches.AsNoTracking().Where(b => b.Name.StartsWith($"Cert Branch {tag}")).Select(b => b.Id).ToListAsync());
        Assert.Equal(8, ids.Distinct().Count());
    }

    [Theory]
    [InlineData(6)]
    [InlineData(12)]
    public async Task Concurrent_payout_generation_for_same_period_pays_once_and_recovers_advance_once(int racers)
    {
        var (staffId, advId) = await NewStaffWithAdvance(30000m, 4000m);
        var from = GdsFixture.Today.AddDays(-30); var to = GdsFixture.Today.AddDays(-1);
        var gate = new TaskCompletionSource();
        var tasks = Enumerable.Range(0, racers).Select(async _ =>
        {
            var c = fx.Factory.Admin();
            await gate.Task;
            var r = await c.PostAsJsonAsync("/api/admin/payroll/payouts/generate", new { from, to, staffIds = new[] { staffId }, deductAdvances = true });
            return r.StatusCode;
        }).ToList();
        gate.SetResult();
        var statuses = await Task.WhenAll(tasks);
        Assert.All(statuses, s => Assert.True(s is HttpStatusCode.OK or HttpStatusCode.Conflict, $"unexpected {(int)s}"));

        var (payouts, adv) = await fx.Sql(async db => (
            await db.StaffPayouts.AsNoTracking().Where(p => p.StaffId == staffId).ToListAsync(),
            await db.StaffAdvances.AsNoTracking().FirstAsync(a => a.Id == advId)));
        var ctx = $"racers={racers} statuses=[{string.Join(",", statuses.Select(s => (int)s))}] payouts=[{string.Join("; ", payouts.Select(p => $"{p.PayoutNo}:{p.Gross}-{p.AdvancesRecovered}={p.Net}"))}] advRecovered={adv.AmountRecovered}";

        Assert.True(payouts.Count == 1, "exactly one payout for the period " + ctx);
        var expectedGross = Math.Round(30000m * 30 / 30m, MidpointRounding.AwayFromZero); // independent: salary × days / 30
        Assert.Equal(expectedGross, payouts[0].Gross);
        Assert.Equal(4000m, payouts[0].AdvancesRecovered);
        Assert.Equal(expectedGross - 4000m, payouts[0].Net);
        Assert.True(adv.AmountRecovered == 4000m && adv.Status == "recovered", "advance recovered exactly once " + ctx);
        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.OK));
    }

    [Fact]
    public async Task Payout_state_machine_draft_approved_paid_and_paid_is_terminal()
    {
        var (staffId, advId) = await NewStaffWithAdvance(15000m, 1000m);
        var c = fx.Factory.Admin();
        var from = GdsFixture.Today.AddDays(-15); var to = GdsFixture.Today.AddDays(-1);
        var gen = await c.PostAsJsonAsync("/api/admin/payroll/payouts/generate", new { from, to, staffIds = new[] { staffId }, deductAdvances = true });
        Assert.Equal(HttpStatusCode.OK, gen.StatusCode);
        var id = await fx.Sql(db => db.StaffPayouts.Where(p => p.StaffId == staffId).Select(p => p.Id).SingleAsync());
        async Task<string> Status() => await fx.Sql(db => db.StaffPayouts.Where(p => p.Id == id).Select(p => p.Status).SingleAsync());

        Assert.Equal("draft", await Status());
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync($"/api/admin/payroll/payouts/{id}/approve", null)).StatusCode);
        Assert.Equal("approved", await Status());
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync($"/api/admin/payroll/payouts/{id}/pay", new { paymentMode = "bank", reference = "CERT-1" })).StatusCode);
        Assert.Equal("paid", await Status());
        // Terminal: approve, pay, adjust and delete are all rejected without changing money.
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsync($"/api/admin/payroll/payouts/{id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync($"/api/admin/payroll/payouts/{id}/pay", new { paymentMode = "bank" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.DeleteAsync($"/api/admin/payroll/payouts/{id}")).StatusCode);
        Assert.Equal("paid", await Status());
        Assert.Equal(1000m, await fx.Sql(db => db.StaffAdvances.Where(a => a.Id == advId).Select(a => a.AmountRecovered).SingleAsync()));
    }

    [Fact]
    public async Task Deleting_a_draft_payout_restores_the_recovered_advance()
    {
        var (staffId, advId) = await NewStaffWithAdvance(15000m, 2500m);
        var c = fx.Factory.Admin();
        var from = GdsFixture.Today.AddDays(-15); var to = GdsFixture.Today.AddDays(-1);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/admin/payroll/payouts/generate", new { from, to, staffIds = new[] { staffId }, deductAdvances = true })).StatusCode);
        var id = await fx.Sql(db => db.StaffPayouts.Where(p => p.StaffId == staffId).Select(p => p.Id).SingleAsync());
        Assert.Equal(2500m, await fx.Sql(db => db.StaffAdvances.Where(a => a.Id == advId).Select(a => a.AmountRecovered).SingleAsync()));
        Assert.True((await c.DeleteAsync($"/api/admin/payroll/payouts/{id}")).IsSuccessStatusCode);
        var adv = await fx.Sql(db => db.StaffAdvances.AsNoTracking().SingleAsync(a => a.Id == advId));
        Assert.Equal(0m, adv.AmountRecovered);
        Assert.Equal("disbursed", adv.Status);
    }
}
