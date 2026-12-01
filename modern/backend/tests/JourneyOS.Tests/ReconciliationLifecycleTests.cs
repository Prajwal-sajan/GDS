using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace JourneyOS.Tests;

/// <summary>
/// RECON-CERT: OTA invoice reconciliation lifecycle across the CSV (/reconciliation/invoices) and v43 (/reconciliation/v43/invoices)
/// surfaces. Oracle: the uploaded statement itself (PNRs absent from GDS must be unmatched_ota, never matched), idempotent
/// re-upload by content hash, invoice-number collision 409, resolution survives recheck, CSV export escapes formulas.
/// </summary>
[Collection("gds")]
public sealed class ReconciliationLifecycleTests(GdsFixture fx)
{
    private static async Task<JsonNode> Ok(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {body}");
        return JsonNode.Parse(body)!;
    }

    [Fact]
    public async Task Upload_dedupe_resolve_recheck_export_and_delete()
    {
        var c = fx.Factory.Admin();
        var tag = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var number = $"CERT-{tag}";
        // Period far in the past so no real RedBus bookings are pulled in as missing_in_ota.
        var csv = "section,pnr,doj,fare,tax,commission,commission_tax,operator_offer,cancellation_charge,take_home\n" +
                  $"sold,GHOST{tag},2001-01-05,1000,50,100,18,0,0,882\n" +
                  $"sold,=HYPERLINK{tag},2001-01-06,500,25,50,9,0,0,441\n";
        var upload = new { fileName = "cert.csv", invoiceNumber = number, periodStart = "2001-01-01", periodEnd = "2001-01-31", csv };

        var first = await Ok(await c.PostAsJsonAsync("/api/admin/reconciliation/invoices", upload));
        var id = (long)first["id"]!;
        Assert.False((bool)first["duplicate"]!);
        Assert.Equal(2, (int)first["totals"]!["missingInGds"]!);
        Assert.Equal(0, (int)first["totals"]!["matched"]!);

        // Same bytes → idempotent; same number, different bytes → 409.
        var again = await Ok(await c.PostAsJsonAsync("/api/admin/reconciliation/invoices", upload));
        Assert.True((bool)again["duplicate"]!);
        Assert.Equal(id, (long)again["id"]!);
        var clash2 = await c.PostAsJsonAsync("/api/admin/reconciliation/invoices", new { upload.fileName, upload.invoiceNumber, upload.periodStart, upload.periodEnd, csv = csv + $"sold,X{tag},2001-01-07,1,0,0,0,0,0,1\n" });
        Assert.Equal(HttpStatusCode.Conflict, clash2.StatusCode);
        Assert.Equal(1, await fx.Sql(db => db.OtaInvoices.CountAsync(x => x.InvoiceNumber == number)));

        // Lists and lines on both surfaces
        Assert.Contains((await Ok(await c.GetAsync("/api/admin/reconciliation/invoices"))).AsArray(), x => (long)x!["id"]! == id);
        Assert.Contains((await Ok(await c.GetAsync("/api/admin/reconciliation/v43/invoices")))["imports"]!.AsArray(), x => (long)x!["id"]! == id);
        var lines = (await Ok(await c.GetAsync($"/api/admin/reconciliation/invoices/{id}/lines"))).AsArray();
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.Equal("unmatched_ota", (string)l!["status"]!));
        var v43 = await Ok(await c.GetAsync($"/api/admin/reconciliation/v43/invoices/{id}/lines?filter=unresolved&limit=10"));
        Assert.Equal(2, (int)v43["count"]!);
        var lineId = (long)lines[0]!["id"]!;

        // Resolve: dispute requires a reason; resolution survives recheck; clear removes it.
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"/api/admin/reconciliation/invoices/{id}/resolve", new { lineId, action = "dispute" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"/api/admin/reconciliation/invoices/{id}/resolve", new { lineId, action = "approve" })).StatusCode);
        await Ok(await c.PostAsJsonAsync($"/api/admin/reconciliation/invoices/{id}/resolve", new { lineId, action = "dispute", note = "Not our PNR" }));
        await Ok(await c.PostAsync($"/api/admin/reconciliation/invoices/{id}/recheck", null));
        await Ok(await c.PostAsync($"/api/admin/reconciliation/v43/invoices/{id}/recheck", null));
        var line = await fx.Sql(db => db.OtaInvoiceLines.AsNoTracking().SingleAsync(l => l.Id == lineId));
        Assert.Equal("dispute", line.ResolutionAction);
        Assert.Equal("Not our PNR", line.ResolutionNote);
        var disputed = await Ok(await c.GetAsync($"/api/admin/reconciliation/v43/invoices/{id}/lines?filter=disputed"));
        Assert.Equal(1, (int)disputed["count"]!);
        await Ok(await c.PostAsJsonAsync($"/api/admin/reconciliation/v43/invoices/{id}/resolve", new { lineId = lineId.ToString(), action = "clear" }));
        Assert.Null(await fx.Sql(db => db.OtaInvoiceLines.Where(l => l.Id == lineId).Select(l => l.ResolutionAction).SingleAsync()));

        // Export: formula injection is neutralised; unknown filter rejected; CSV uploads have no source PDF.
        var export = await c.GetAsync($"/api/admin/reconciliation/v43/invoices/{id}/export.csv");
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        var text = await export.Content.ReadAsStringAsync();
        Assert.Contains($"\"'=HYPERLINK{tag}\"", text);
        Assert.DoesNotContain($"\"=HYPERLINK{tag}\"", text);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync($"/api/admin/reconciliation/v43/invoices/{id}/export.csv?filter=bogus")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/admin/reconciliation/v43/invoices/{id}/original.pdf")).StatusCode);

        // v43 upload adapter guards
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/admin/reconciliation/v43/invoices", new { otaSlug = "abhibus", fileName = "a.pdf", base64 = "JVBERi0=" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/admin/reconciliation/v43/invoices", new { otaSlug = "redbus", fileName = "a.txt", base64 = "JVBERi0=" })).StatusCode);
        Assert.Equal(422, (int)(await c.PostAsJsonAsync("/api/admin/reconciliation/v43/invoices", new { otaSlug = "redbus", fileName = "a.pdf", base64 = Convert.ToBase64String("%PDF-garbage"u8.ToArray()) })).StatusCode);

        // Delete requires typed confirmation
        Assert.Equal(HttpStatusCode.BadRequest, (await c.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/admin/reconciliation/v43/invoices/{id}") { Content = JsonContent.Create(new { confirm = "nope" }) })).StatusCode);
        await Ok(await c.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/admin/reconciliation/v43/invoices/{id}") { Content = JsonContent.Create(new { confirm = number }) }));
        Assert.False(await fx.Sql(db => db.OtaInvoices.AnyAsync(x => x.Id == id)));
        Assert.False(await fx.Sql(db => db.OtaInvoiceLines.AnyAsync(x => x.InvoiceId == id)));
    }
}
