using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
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

    [Fact]
    public async Task Manual_advance_recovery_is_exact_rejects_over_recovery_and_is_race_safe()
    {
        var (_, advId) = await NewStaffWithAdvance(10000m, 3000m);
        var c = fx.Factory.Admin();
        var u = $"/api/admin/payroll/advances/{advId}/recover";
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(u, new { amount = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(u, new { amount = 3000.01m })).StatusCode); // more than outstanding
        Assert.Equal(0m, await fx.Sql(db => db.StaffAdvances.Where(a => a.Id == advId).Select(a => a.AmountRecovered).SingleAsync()));

        // 10 concurrent recoveries of 100 must total exactly 1000 (no lost update).
        var gate = new TaskCompletionSource();
        var tasks = Enumerable.Range(0, 10).Select(async _ => { var cc = fx.Factory.Admin(); await gate.Task; return (await cc.PostAsJsonAsync(u, new { amount = 100 })).StatusCode; }).ToList();
        gate.SetResult();
        var st = await Task.WhenAll(tasks);
        Assert.All(st, s => Assert.Equal(HttpStatusCode.OK, s));
        Assert.Equal(1000m, await fx.Sql(db => db.StaffAdvances.Where(a => a.Id == advId).Select(a => a.AmountRecovered).SingleAsync()));

        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync(u, new { amount = 2000 })).StatusCode);
        var adv = await fx.Sql(db => db.StaffAdvances.AsNoTracking().SingleAsync(a => a.Id == advId));
        Assert.Equal(3000m, adv.AmountRecovered);
        Assert.Equal("recovered", adv.Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(u, new { amount = 1 })).StatusCode); // nothing outstanding
    }

    [Fact]
    public async Task Preview_matches_independent_salary_oracle_and_summary_tracks_paid_net()
    {
        var (staffId, _) = await NewStaffWithAdvance(30000m, 4000m);
        var c = fx.Factory.Admin();
        var from = GdsFixture.Today.AddDays(-30); var to = GdsFixture.Today.AddDays(-1);
        var pv = await c.GetJson($"/api/admin/payroll/payouts/preview?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");
        var row = pv["rows"]!.AsArray().Single(r => (long)r!["staff_id"]! == staffId)!;
        Assert.Equal(30000m, (decimal)row["gross"]!);            // salary × 30 days / 30
        Assert.Equal(4000m, (decimal)row["advances_outstanding"]!);

        var before = await c.GetJson("/api/admin/payroll/payouts/summary");
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/admin/payroll/payouts/generate", new { from, to, staffIds = new[] { staffId }, deductAdvances = true })).StatusCode);
        var id = await fx.Sql(db => db.StaffPayouts.Where(p => p.StaffId == staffId).Select(p => p.Id).SingleAsync());
        var mid = await c.GetJson("/api/admin/payroll/payouts/summary");
        Assert.Equal((decimal)before["total_pending_approval"]! + 26000m, (decimal)mid["total_pending_approval"]!);
        await c.PostAsync($"/api/admin/payroll/payouts/{id}/approve", null);
        await c.PostAsJsonAsync($"/api/admin/payroll/payouts/{id}/pay", new { paymentMode = "bank" });
        var after = await c.GetJson("/api/admin/payroll/payouts/summary");
        Assert.Equal((decimal)before["total_paid_this_month"]! + 26000m, (decimal)after["total_paid_this_month"]!);
        Assert.Equal((decimal)before["total_pending_approval"]!, (decimal)after["total_pending_approval"]!);

        // Period now paid → staff leaves the preview.
        var pv2 = await c.GetJson($"/api/admin/payroll/payouts/preview?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");
        Assert.DoesNotContain(pv2["rows"]!.AsArray(), r => (long)r!["staff_id"]! == staffId);
    }

    [Fact]
    public async Task Attendance_generation_is_idempotent()
    {
        var c = fx.Factory.Admin();
        var from = GdsFixture.Today.AddDays(-7); var to = GdsFixture.Today;
        var preexisting = await fx.Sql(db => db.StaffAttendance.Select(a => a.Id).ToListAsync());
        try
        {
        var r1 = await c.PostAsJsonAsync("/api/admin/payroll/attendance/generate", new { from, to });
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        var count = await fx.Sql(db => db.StaffAttendance.CountAsync(a => a.Date >= from && a.Date <= to));
        var again = JsonNode.Parse(await (await c.PostAsJsonAsync("/api/admin/payroll/attendance/generate", new { from, to })).Content.ReadAsStringAsync())!;
        Assert.Equal(0, (int)again["generated"]!);
        Assert.Equal(count, await fx.Sql(db => db.StaffAttendance.CountAsync(a => a.Date >= from && a.Date <= to)));
        // (staff, date) unique
        Assert.Equal(0, await fx.Sql(db => db.StaffAttendance.GroupBy(a => new { a.StaffId, a.Date }).CountAsync(g => g.Count() > 1)));
        }
        finally
        {
            // Isolation: legacy-import tests assert exact auto-attendance counts.
            await fx.Sql(db => db.StaffAttendance.Where(a => !preexisting.Contains(a.Id)).ExecuteDeleteAsync());
        }
    }
}
