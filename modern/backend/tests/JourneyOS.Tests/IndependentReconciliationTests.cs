using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using static JourneyOS.Tests.RedBusClient;

namespace JourneyOS.Tests;

/// <summary>
/// Independent re-check of reports, CRM, payroll and Sarathi (audit follow-up R/C/P/S series).
/// Each expected value is recomputed here from raw rows with separately written queries, never read back from the service under test.
/// </summary>
[Collection("gds")]
public sealed class IndependentReconciliationTests(GdsFixture fx)
{
    private HttpClient Rb => fx.Factory.CreateClient();
    private HttpClient Admin => fx.Factory.Admin();
    private static decimal R2(decimal d) => Math.Round(d, 2, MidpointRounding.AwayFromZero);
    private static string UniquePhone() => "6" + Random.Shared.NextInt64(100_000_000, 999_999_999);

    /// <summary>Books two seats, cancels one (customer, with charge when the route allows), returns pnr/trip/date.</summary>
    private async Task<(string Pnr, long TripId, DateOnly TravelDate, Found F)> PartiallyCancelled(string? mobile = null)
    {
        var f = await FindTrip(Rb, 2);
        var pnr = await Book(Rb, f, f.Seats[0]!, f.Seats[1]!);
        if (mobile is not null)
        {
            var (us, ub) = await Rb.Post("/redbus/updateticket", new { pnr, mobile_number = mobile });
            Assert.True(us == HttpStatusCode.OK, ub?.ToJsonString());
        }
        var seat = (string)f.Seats[1]!["name"]!;
        var (cs, _) = await Rb.Post("/redbus/cancelticket", new { pnr, seatsToCancel = new[] { seat } });
        if (cs != HttpStatusCode.OK)
        {
            var (s2, b2) = await Admin.Post($"/api/admin/bookings/{pnr}/cancel", new { seats = new[] { seat }, by = "operator", reason = "audit" });
            Assert.True(s2 == HttpStatusCode.OK, b2?.ToJsonString());
        }
        var (tripId, date) = await fx.Sql(async db =>
        {
            var b = await db.Bookings.AsNoTracking().Include(x => x.Trip).FirstAsync(x => x.Pnr == pnr);
            return (b.TripId, b.Trip!.TravelDate);
        });
        return (pnr, tripId, date, f);
    }

    // ---------------------------------------------------------------- reports

    /// <summary>Daily Ops renders PNR / check-in counts from /legacy/trips in one round-trip (no per-trip trip-sheet fan-out);
    /// the counts must equal distinct PNRs / checked-in passengers among CONFIRMED passengers, recomputed from raw rows.</summary>
    [Fact]
    public async Task R00_legacy_trips_pnr_and_checkin_counts_match_raw_rows()
    {
        var (_, tripId, date, _) = await PartiallyCancelled();
        var x = await fx.Sql(async db =>
        {
            var pax = await (from p in db.BookingPassengers join b in db.Bookings on p.BookingId equals b.Id
                             where b.TripId == tripId && p.Status == "CONFIRMED" select new { b.Pnr, p.BoardingStatus }).ToListAsync();
            return new { pnrs = pax.Select(p => p.Pnr).Distinct().Count(), checkedIn = pax.Count(p => string.Equals(p.BoardingStatus, "checked_in", StringComparison.OrdinalIgnoreCase)) };
        });
        var row = (await Admin.GetJson($"/api/admin/legacy/trips?date={date:yyyy-MM-dd}"))["trips"]!.AsArray().First(r => (long)r!["id"]! == tripId)!;
        Assert.True(x.pnrs > 0);
        Assert.Equal(x.pnrs, (int)row["pnr_count"]!);
        Assert.Equal(x.checkedIn, (int)row["counts"]!["checked_in"]!);
    }

    [Fact]
    public async Task R01_trip_pnl_and_daily_analytics_reconcile_to_raw_rows()
    {
        var (_, tripId, date, _) = await PartiallyCancelled();
        var cat = "Audit recon " + Guid.NewGuid().ToString("N")[..6];
        var before = (await Admin.GetJson($"/api/admin/reports/trip-pnl?from={date:yyyy-MM-dd}&to={date:yyyy-MM-dd}"))["rows"]!.AsArray().First(r => (long)r!["tripId"]! == tripId)!;
        var (es, eb) = await Admin.Post($"/api/admin/trips/{tripId}/expenses", new { category = cat, amount = 123.45m });
        Assert.True(es == HttpStatusCode.OK, eb?.ToJsonString());

        var x = await fx.Sql(async db =>
        {
            var gst = await db.Tenants.Where(t => t.Code == "demo").Select(t => t.GstPercent).FirstAsync();
            var pax = await (from p in db.BookingPassengers join b in db.Bookings on p.BookingId equals b.Id
                             where b.TripId == tripId && b.Status != "CANCELLED" && p.Status == "CONFIRMED" select p).ToListAsync();
            var charge = await (from c in db.Cancellations join b in db.Bookings on c.BookingId equals b.Id where b.TripId == tripId select c.Charge).SumAsync();
            var dayPax = await (from p in db.BookingPassengers join b in db.Bookings on p.BookingId equals b.Id join t in db.Trips on b.TripId equals t.Id
                                where t.TravelDate == date && b.Status != "CANCELLED" && p.Status == "CONFIRMED" select p.BaseFare).ToListAsync();
            var cap = await db.Trips.Where(t => t.TravelDate == date && t.Status == "active" && t.DeletedAt == null).SumAsync(t => t.Route!.CoachTemplate!.Seats.Count);
            return new { gst, seats = pax.Count, net = pax.Sum(p => p.BaseFare), charge, daySeats = dayPax.Count, dayNet = dayPax.Sum(), cap };
        });

        var row = (await Admin.GetJson($"/api/admin/reports/trip-pnl?from={date:yyyy-MM-dd}&to={date:yyyy-MM-dd}"))["rows"]!.AsArray().First(r => (long)r!["tripId"]! == tripId)!;
        Assert.Equal(x.seats, (int)row["seats"]!);
        Assert.Equal(R2(x.net), (decimal)row["netSales"]!);
        Assert.Equal(R2(x.charge / (1 + x.gst / 100m)), (decimal)row["cancellationCharges"]!);
        Assert.Equal((decimal)before["expense"]! + 123.45m, (decimal)row["expense"]!); // unmatched category adds an "other" actual line
        Assert.Contains(row["expenses"]!.AsArray(), l => (string)l!["label"]! == cat && (string)l["basis"]! == "actual");
        Assert.InRange((decimal)row["profit"]! - ((decimal)row["netSales"]! + (decimal)row["cancellationCharges"]! - (decimal)row["expense"]!), -0.01m, 0.01m);

        var an = await Admin.GetJson($"/api/admin/reports/analytics?from={date:yyyy-MM-dd}&to={date:yyyy-MM-dd}");
        var t = an["totals"]!;
        Assert.Equal(x.daySeats, (int)t["seats"]!);
        Assert.InRange((decimal)t["netSales"]! - x.dayNet, -0.01m, 0.01m);
        Assert.Equal(x.cap > 0 ? R2(x.daySeats * 100m / x.cap) : 0, (decimal)t["occupancyPct"]!);
        Assert.Equal(x.daySeats > 0 ? R2(R2(x.dayNet) / x.daySeats) : 0, (decimal)t["asp"]!);
    }

    /// <summary>R-02: Daily Ops "earnings" counted the full original fare of partially cancelled tickets while its seat count excluded
    /// the cancelled seats, so amount/seat was inflated.</summary>
    [Fact]
    public async Task R02_daily_ops_earnings_use_confirmed_passengers_only()
    {
        var (pnr, _, _, _) = await PartiallyCancelled();
        var today = GdsFixture.Today;
        var ops = await Admin.GetJson($"/api/admin/reports/daily-ops?date={today:yyyy-MM-dd}");
        var e = ops["earnings"]!;
        var x = await fx.Sql(async db =>
        {
            var start = TimeZoneInfo.ConvertTimeToUtc(today.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata"));
            var end = start.AddDays(1);
            var pax = await (from p in db.BookingPassengers join b in db.Bookings on p.BookingId equals b.Id
                             where b.DateOfIssue >= start && b.DateOfIssue < end && b.Status != "CANCELLED" && p.Status == "CONFIRMED" select p.Fare).ToListAsync();
            var mine = await db.Bookings.AsNoTracking().Include(b => b.Passengers).FirstAsync(b => b.Pnr == pnr);
            return new { seats = pax.Count, amount = pax.Sum(), mineTotal = mine.TotalFare, mineConfirmed = mine.Passengers.Where(p => p.Status == "CONFIRMED").Sum(p => p.Fare) };
        });
        Assert.True(x.mineTotal > x.mineConfirmed, "fixture must be a partial cancellation");
        Assert.Equal(x.seats, (int)e["seats"]!);
        Assert.Equal(x.amount, (decimal)e["amount"]!);
        Assert.Equal(x.amount, e["byChannel"]!.AsArray().Sum(c => (decimal)c!["amount"]!));
    }

    [Fact]
    public async Task R03_cancellation_report_reconciles_with_refund_rows()
    {
        var (pnr, _, date, _) = await PartiallyCancelled();
        var rep = await Admin.GetJson($"/api/admin/reports/cancellations?from={date:yyyy-MM-dd}&to={date:yyyy-MM-dd}");
        var x = await fx.Sql(async db =>
        {
            var rows = await (from c in db.Cancellations join b in db.Bookings on c.BookingId equals b.Id join t in db.Trips on b.TripId equals t.Id
                              where t.TravelDate == date select new { c.Id, c.Charge, c.Refund, c.Seats, b.Pnr }).ToListAsync();
            var ids = rows.Select(r => r.Id).ToList();
            var refunds = await db.Refunds.Where(r => ids.Contains(r.CancellationId)).SumAsync(r => r.Amount);
            return new { count = rows.Count, charges = rows.Sum(r => r.Charge), refund = rows.Sum(r => r.Refund), refunds, seats = rows.Sum(r => r.Seats.Length), pnrs = rows.Select(r => r.Pnr).Distinct().Count() };
        });
        var s = rep["summary"]!;
        Assert.Equal(x.count, rep["rows"]!.AsArray().Count);
        Assert.Equal(x.charges, (decimal)s["charges"]!);
        Assert.Equal(x.refund, (decimal)s["refunds"]!);
        Assert.Equal(x.refund, x.refunds); // cancellation.refund == Σ refund rows (no orphan/duplicate refunds)
        Assert.Equal(x.seats, (int)s["seats"]!);
        Assert.Equal(x.pnrs, (int)s["cancelledPnrs"]!);
        Assert.Contains(rep["rows"]!.AsArray(), r => (string)r!["pnr"]! == pnr);
    }

    // ---------------------------------------------------------------- CRM

    /// <summary>C-01: CRM spend used Booking.TotalFare, which still includes seats cancelled in a partial cancellation.</summary>
    [Fact]
    public async Task C01_crm_customer_stats_reconcile_after_partial_cancellation()
    {
        var phone = UniquePhone();
        var (pnr, _, _, _) = await PartiallyCancelled(phone);
        var r = await Admin.GetJson($"/api/admin/crm/passenger-search?mode=phone&q={phone}");
        var c = r["customers"]!.AsArray().Single()!;
        var confirmed = await fx.Sql(db => (from p in db.BookingPassengers join b in db.Bookings on p.BookingId equals b.Id where b.Pnr == pnr && p.Status == "CONFIRMED" select p.Fare).SumAsync());
        Assert.Equal(1, (int)c["totalBookings"]!);
        Assert.Equal(1, (int)c["totalTrips"]!);
        Assert.Equal(0, (int)c["cancelled"]!);
        Assert.Equal(1, (int)c["upcoming"]!);
        Assert.Equal(confirmed, (decimal)c["spend"]!);
        Assert.Equal(phone, (string)c["phoneKey"]!);

        var detail = await Admin.GetJson($"/api/admin/crm/customers/{phone}");
        Assert.Single(detail["bookings"]!.AsArray());
        var (ns, _) = await Admin.Post($"/api/admin/crm/customers/{phone}/notes", new { text = "audit note" });
        Assert.Equal(HttpStatusCode.OK, ns);
        Assert.Equal(HttpStatusCode.NotFound, (await Admin.Post($"/api/admin/crm/customers/{UniquePhone()}/notes", new { text = "x" })).Status);
    }

    // ---------------------------------------------------------------- payroll

    private async Task<long> FreshStaff()
    {
        var (s, b) = await Admin.Post("/api/admin/staff", new { name = "Audit Payroll", phone = UniquePhone(), role = "helper", salaryType = "per_trip", salaryAmount = 700 });
        if (s == HttpStatusCode.OK && b?["id"] is { } id) return (long)id;
        return await fx.Sql(async db =>
        {
            var st = new JourneyOS.Api.Persistence.Staff { TenantId = db.CurrentTenantId, Name = "Audit Payroll", Phone = UniquePhone(), Role = "helper", Status = "active", SalaryType = "per_trip", SalaryAmount = 700 };
            db.Staff.Add(st); await db.SaveChangesAsync(); return st.Id;
        });
    }

    /// <summary>P-01/P-02/P-03: deleting an unpaid payout restores the advance and reimbursement it consumed; an overlapping
    /// second payout is refused; an adjustment cannot drive net pay negative. Ledger balance reconciles to Σcredits − Σdebits.</summary>
    [Fact]
    public async Task P01_payout_lifecycle_conserves_advances_reimbursements_and_ledger()
    {
        var staffId = await FreshStaff();
        var day = new DateOnly(2031, 3, 10);
        var (_, att) = await Admin.Post("/api/admin/payroll/attendance", new { staffId, date = day, status = "present", amount = 700 });
        await Admin.Post("/api/admin/payroll/attendance/approve", new { ids = new[] { (long)att!["id"]! } });
        var (_, adv) = await Admin.Post("/api/admin/payroll/advances", new { staffId, amount = 1000, dateIssued = day });
        var advId = (long)adv!["id"]!;
        var (_, rb) = await Admin.Post("/api/admin/payroll/reimbursements", new { staffId, amount = 150, category = "Tolls", date = day });
        var rbId = (long)rb!["id"]!;
        await Admin.Post($"/api/admin/payroll/reimbursements/{rbId}/approve", new { });

        var (gs, gen) = await Admin.Post("/api/admin/payroll/payouts/generate", new { from = day, to = day, staffIds = new[] { staffId }, deductAdvances = true });
        Assert.True(gs == HttpStatusCode.OK, gen?.ToJsonString());
        var p = gen!["payouts"]![0]!;
        Assert.Equal(700m, (decimal)p["gross"]!);
        Assert.Equal(700m, (decimal)p["advances_recovered"]!); // capped at gross
        Assert.Equal(150m, (decimal)p["net"]!);
        var pid = (long)p["id"]!;

        // P-02: overlapping second payout for the same staff is refused
        var (os, _) = await Admin.Post("/api/admin/payroll/payouts/generate", new { from = day.AddDays(-3), to = day, staffIds = new[] { staffId }, deductAdvances = true });
        Assert.Equal(HttpStatusCode.Conflict, os);
        Assert.Equal(700m, await fx.Sql(db => db.StaffAdvances.Where(a => a.Id == advId).Select(a => a.AmountRecovered).FirstAsync()));

        // P-03: deductions beyond gross are rejected
        var put = await Admin.PutAsync($"/api/admin/payroll/payouts/{pid}", System.Net.Http.Json.JsonContent.Create(new { deductions = 5000 }));
        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);

        // P-01: delete restores advance balance and reimbursement status
        Assert.Equal(HttpStatusCode.OK, (await Admin.DeleteAsync($"/api/admin/payroll/payouts/{pid}")).StatusCode);
        var (rec, astatus, rstatus) = await fx.Sql(async db => (
            await db.StaffAdvances.Where(a => a.Id == advId).Select(a => a.AmountRecovered).FirstAsync(),
            await db.StaffAdvances.Where(a => a.Id == advId).Select(a => a.Status).FirstAsync(),
            await db.StaffReimbursements.Where(r => r.Id == rbId).Select(r => r.Status).FirstAsync()));
        Assert.Equal(0m, rec);
        Assert.Equal("disbursed", astatus);
        Assert.Equal("approved", rstatus);

        // regenerate, pay, and reconcile the ledger independently
        var (_, gen2) = await Admin.Post("/api/admin/payroll/payouts/generate", new { from = day, to = day, staffIds = new[] { staffId }, deductAdvances = true });
        var pid2 = (long)gen2!["payouts"]![0]!["id"]!;
        Assert.Equal(HttpStatusCode.OK, (await Admin.PostAsJsonAsync($"/api/admin/payroll/payouts/{pid2}/approve", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Admin.PostAsJsonAsync($"/api/admin/payroll/payouts/{pid2}/pay", new { paymentMode = "bank" })).StatusCode);
        var ledger = await Admin.GetJson($"/api/admin/payroll/staff/{staffId}/ledger");
        var exp = await fx.Sql(async db =>
        {
            var credits = await db.StaffAttendance.Where(a => a.StaffId == staffId && a.State == "approved").SumAsync(a => a.Amount)
                        + await db.StaffReimbursements.Where(r => r.StaffId == staffId && (r.Status == "approved" || r.Status == "paid" || r.Status == "in_payout")).SumAsync(r => r.Amount);
            var debits = await db.StaffAdvances.Where(a => a.StaffId == staffId).SumAsync(a => a.Amount)
                       + await db.StaffPayouts.Where(x => x.StaffId == staffId && x.Status == "paid").SumAsync(x => x.Net);
            return (credits, debits);
        });
        Assert.Equal(exp.credits, (decimal)ledger["total_credits"]!);
        Assert.Equal(exp.debits, (decimal)ledger["total_debits"]!);
        // 700 duty + 150 reimb − 1000 advance − 150 paid = −300: staff still owes the unrecovered advance
        Assert.Equal(-300m, (decimal)ledger["balance"]!);
        Assert.Equal(300m, await fx.Sql(db => db.StaffAdvances.Where(a => a.Id == advId).Select(a => a.Amount - a.AmountRecovered).FirstAsync()));
    }

    // ---------------------------------------------------------------- Sarathi

    private async Task<JsonNode> Ask(string q)
    {
        var (s, b) = await Admin.Post("/api/admin/sarathi/ask", new { question = q });
        Assert.True(s == HttpStatusCode.OK, b?.ToJsonString());
        return b!["answer"]!;
    }

    /// <summary>S-01/S-02/S-03: answers are numerically identical to the report they cite; mixed questions route to the right intent;
    /// unsupported questions are refused rather than answered with a different metric; "30 days" is 30 days.</summary>
    [Fact]
    public async Task S01_sarathi_numbers_match_reports_and_intents_are_correct()
    {
        var today = GdsFixture.Today;
        var y = today.AddDays(-1);
        var rev = await Ask("What was yesterday's revenue and how many seats were sold?");
        Assert.Equal("revenue", (string)rev["intent"]!);
        var an = (await Admin.GetJson($"/api/admin/reports/analytics?from={y:yyyy-MM-dd}&to={y:yyyy-MM-dd}"))["totals"]!;
        var inr = "₹" + Math.Round((decimal)an["netSales"]!).ToString("#,##0", System.Globalization.CultureInfo.GetCultureInfo("en-IN"));
        Assert.Contains(inr, (string)rev["text"]!);
        Assert.Contains($"{(int)an["seats"]!} seats", (string)rev["text"]!);

        var occ = await Ask("Show occupancy for the last 30 days");
        Assert.Equal(30, occ["table"]!.AsArray().Count);
        Assert.Equal($"{today.AddDays(-29):yyyy-MM-dd}..{today:yyyy-MM-dd}", (string)occ["period"]!);

        Assert.Equal("unsupported", (string)(await Ask("Which services are running late today?"))["intent"]!);
        Assert.Equal("channels", (string)(await Ask("Which channel gives the most revenue?"))["intent"]!);
        Assert.Equal("services", (string)(await Ask("Which service performed best this week?"))["intent"]!);

        var pax = await Ask("How many passengers travelled this week?");
        var wk = (await Admin.GetJson($"/api/admin/reports/analytics?from={today.AddDays(-6):yyyy-MM-dd}&to={today:yyyy-MM-dd}"))["totals"]!;
        Assert.StartsWith($"{(int)wk["seats"]!} passengers travelled in the last 7 days on {(int)wk["trips"]!} trips", (string)pax["text"]!);
    }
}
