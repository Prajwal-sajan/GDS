using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace JourneyOS.Tests;

/// <summary>
/// VEHICLE-CERT: vehicle detail workspace (details, documents, maintenance, archive) with the database as oracle.
/// Covers file magic-byte validation, replace-archives-previous, partial maintenance update preserving untouched fields,
/// and attachment headers.
/// </summary>
[Collection("gds")]
public sealed class VehicleDetailLifecycleTests(GdsFixture fx)
{
    private static readonly string Pdf = "data:application/pdf;base64," + Convert.ToBase64String("%PDF-1.4\n%cert\n"u8.ToArray());
    private static readonly string FakePdf = "data:application/pdf;base64," + Convert.ToBase64String("<html>not a pdf</html>"u8.ToArray());

    private static async Task<JsonObject> Ok(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.OK, $"{(int)r.StatusCode} {body}");
        return JsonNode.Parse(body)!.AsObject();
    }

    private Task<long> AnyVehicle() => fx.Sql(db => db.Vehicles.OrderBy(v => v.Id).Select(v => v.Id).FirstAsync());

    [Fact]
    public async Task Details_update_validates_and_persists()
    {
        var c = fx.Factory.Admin(); var id = await AnyVehicle();
        await Ok(await c.PutAsJsonAsync($"/api/admin/vehicles/{id}/detail", new { model_name = "Cert Model", manufacture_year = "2020", gps_enabled = true, tags = new { depot = "BLR" } }));
        var d = await Ok(await c.GetAsync($"/api/admin/vehicles/{id}/detail"));
        Assert.Equal("Cert Model", (string)d["vehicle"]!["model_name"]!);
        Assert.Equal("BLR", (string)d["vehicle"]!["tags"]!["depot"]!);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"/api/admin/vehicles/{id}/detail", new { manufacture_year = "1800" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"/api/admin/vehicles/{id}/detail", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/admin/vehicles/999999999/detail")).StatusCode);
    }

    [Fact]
    public async Task Documents_upload_replace_update_archive_delete_and_reject_spoofed_files()
    {
        var c = fx.Factory.Admin(); var id = await AnyVehicle();
        var u = $"/api/admin/vehicles/{id}/documents";
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(u, new { documentType = "PUC", fileName = "x.pdf", fileData = FakePdf })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(u, new { documentType = "BOGUS", fileName = "x.pdf", fileData = Pdf })).StatusCode);

        var first = (long)(await Ok(await c.PostAsJsonAsync(u, new { documentType = "PUC", fileName = "puc.pdf", fileData = Pdf, expiryDate = "2030-01-01" })))["document"]!["id"]!;
        var second = await Ok(await c.PostAsJsonAsync(u, new { documentType = "PUC", fileName = "puc2.pdf", fileData = Pdf }));
        Assert.True((int)second["replaced"]! >= 1);
        var sid = (long)second["document"]!["id"]!;
        Assert.Equal("replaced", await fx.Sql(db => db.ComplianceDocuments.Where(d => d.Id == first).Select(d => d.ArchiveReason).SingleAsync()));

        var f = await c.GetAsync($"{u}/{sid}/file");
        Assert.Equal(HttpStatusCode.OK, f.StatusCode);
        Assert.Equal("application/pdf", f.Content.Headers.ContentType!.MediaType);
        Assert.Equal("%PDF-", (await f.Content.ReadAsStringAsync())[..5]);

        await Ok(await c.PutAsJsonAsync($"{u}/{sid}", new { visibility = "public", documentNumber = "PUC-1" }));
        Assert.Equal("PUC-1", await fx.Sql(db => db.ComplianceDocuments.Where(d => d.Id == sid).Select(d => d.DocumentNumber).SingleAsync()));
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"{u}/{sid}", new { })).StatusCode);
        await Ok(await c.PostAsync($"{u}/{sid}/archive", null));
        Assert.Equal(HttpStatusCode.NotFound, (await c.PutAsJsonAsync($"{u}/{sid}", new { visibility = "private" })).StatusCode); // archived is read-only

        var third = (long)(await Ok(await c.PostAsJsonAsync(u, new { documentType = "TAX", fileName = "tax.pdf", fileData = Pdf })))["document"]!["id"]!;
        await Ok(await c.DeleteAsync($"{u}/{third}"));
        Assert.False(await fx.Sql(db => db.ComplianceDocuments.AnyAsync(d => d.Id == third)));
    }

    [Fact]
    public async Task Maintenance_partial_update_preserves_untouched_fields_and_archive_is_terminal()
    {
        var c = fx.Factory.Admin(); var id = await AnyVehicle();
        var u = $"/api/admin/vehicles/{id}/maintenance";
        var rec = await Ok(await c.PostAsJsonAsync(u, new { type = "service", label = "Cert service", serviceDate = "2026-11-01", odometerKm = 120000, nextDueKm = 130000, cost = 4500, fileName = "bill.pdf", fileData = Pdf }));
        var rid = (long)rec["record"]!["id"]!;

        await Ok(await c.PutAsJsonAsync($"{u}/{rid}", new { notes = "only notes changed" }));
        var row = await fx.Sql(db => db.VehicleMaintenance.AsNoTracking().SingleAsync(r => r.Id == rid));
        Assert.Equal("only notes changed", row.Notes);
        Assert.Equal(4500m, row.Cost);
        Assert.Equal(120000m, row.OdometerKm);
        Assert.Equal(130000m, row.NextDueKm);
        Assert.Equal(new DateOnly(2026, 11, 1), row.ServiceDate);

        await Ok(await c.PutAsJsonAsync($"{u}/{rid}", new { nextDueKm = (decimal?)null }));
        row = await fx.Sql(db => db.VehicleMaintenance.AsNoTracking().SingleAsync(r => r.Id == rid));
        Assert.Null(row.NextDueKm);           // explicit null clears
        Assert.Equal(4500m, row.Cost);         // absent key preserved

        var f = await c.GetAsync($"{u}/{rid}/file");
        Assert.Equal(HttpStatusCode.OK, f.StatusCode);
        Assert.Contains("nosniff", f.Headers.TryGetValues("X-Content-Type-Options", out var v) ? string.Join(",", v) : "");

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"{u}/{rid}", new { cost = -1 })).StatusCode);
        await Ok(await c.PostAsync($"{u}/{rid}/archive", null));
        Assert.Equal(HttpStatusCode.NotFound, (await c.PutAsJsonAsync($"{u}/{rid}", new { notes = "x" })).StatusCode);
    }
}
