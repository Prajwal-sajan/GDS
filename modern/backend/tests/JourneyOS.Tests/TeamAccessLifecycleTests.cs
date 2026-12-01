using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace JourneyOS.Tests;

/// <summary>
/// TEAM-ACCESS-CERT: full lifecycle of users, branches, custom roles, groups and restrictive rules (v26/v28), including the
/// referential guards (branch with users, role with users, group with rules) and the database as an independent oracle.
/// </summary>
[Collection("gds")]
public sealed class TeamAccessLifecycleTests(GdsFixture fx)
{
    private const string V26 = "/api/admin/team-access/v26", V28 = "/api/admin/team-access/v28";

    private static async Task<JsonObject> Ok(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.OK, $"{(int)r.StatusCode} {body}");
        return JsonNode.Parse(body)!.AsObject();
    }

    [Fact]
    public async Task Users_branches_roles_groups_rules_lifecycle_with_referential_guards()
    {
        var c = fx.Factory.Admin();
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var phone = "9" + Random.Shared.NextInt64(100_000_000, 999_999_999);

        // Branch create/update
        var branch = await Ok(await c.PostAsJsonAsync($"{V26}/branches", new { name = $"Cert {tag}", code = $"B{tag}" }));
        var bid = (long)branch["id"]!;
        var upd = await Ok(await c.PutAsJsonAsync($"{V26}/branches/{bid}", new { name = $"Cert {tag} renamed", code = $"B{tag}" }));
        Assert.Equal($"Cert {tag} renamed", (string)upd["name"]!);
        Assert.Equal($"Cert {tag} renamed", await fx.Sql(db => db.Branches.Where(b => b.Id == bid).Select(b => b.Name).SingleAsync()));

        // Custom role from a template
        var role = await Ok(await c.PostAsJsonAsync($"{V26}/roles", new { name = $"Cert role {tag}", starts_from = "viewer" }));
        var key = (string)role["key"]!;
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"{V26}/roles", new { name = $"Cert role {tag}" })).StatusCode); // duplicate

        // User in branch with custom role; duplicate phone rejected
        var user = await Ok(await c.PostAsJsonAsync($"{V26}/users", new { phone, name = $"Cert User {tag}", role = key, branch_id = bid }));
        var uid = (long)user["id"]!;
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync($"{V26}/users", new { phone, name = "dup", role = "viewer" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"{V26}/users/{uid}", new { phone = "9000000001" })).StatusCode); // phone immutable
        await Ok(await c.PutAsJsonAsync($"{V26}/users/{uid}", new { name = $"Cert User {tag} 2" }));
        Assert.Equal($"Cert User {tag} 2", await fx.Sql(db => db.Users.Where(u => u.Id == uid).Select(u => u.Name).SingleAsync()));

        var ev = await Ok(await c.GetAsync($"{V26}/evaluate/{uid}"));
        Assert.Equal(bid, (long)ev["branches"]!.AsArray().Single()!["id"]!);

        // Guards: branch with users, role with users
        Assert.Equal(HttpStatusCode.Conflict, (await c.DeleteAsync($"{V26}/branches/{bid}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.DeleteAsync($"{V26}/roles/{key}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.DeleteAsync($"{V26}/roles/viewer")).StatusCode);

        // Group with member, rule targeting group, group delete blocked while rule exists
        var group = await Ok(await c.PostAsJsonAsync($"{V28}/groups", new { name = $"Cert group {tag}" }));
        var gid = (long)group["id"]!;
        var gu = await Ok(await c.PutAsJsonAsync($"{V28}/groups/{gid}", new { name = $"Cert group {tag}", user_ids = new[] { uid } }));
        Assert.Equal(uid, (long)gu["user_ids"]!.AsArray().Single()!);
        var rule = await Ok(await c.PostAsJsonAsync($"{V28}/rules", new { name = $"Cert RO {tag}", effect = "deny", action_key = "*", subject_type = "group", subject_id = gid, condition = new { kind = "write_action" } }));
        var rid = (long)rule["id"]!;
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"{V28}/rules", new { name = "Grant", effect = "allow", action_key = "*", subject_type = "all" })).StatusCode); // rules cannot grant
        Assert.Contains((await Ok(await c.GetAsync($"{V28}/rules")))["rules"]!.AsArray(), r => (long)r!["id"]! == rid);
        await Ok(await c.PutAsJsonAsync($"{V28}/rules/{rid}", new { name = $"Cert RO {tag} v2" }));
        Assert.Equal(HttpStatusCode.Conflict, (await c.DeleteAsync($"{V28}/groups/{gid}")).StatusCode);
        await Ok(await c.DeleteAsync($"{V28}/rules/{rid}"));
        await Ok(await c.DeleteAsync($"{V28}/groups/{gid}"));

        // Role matrix batch: optimistic concurrency on the revision, unknown/owner roles rejected, DB doc updated.
        var rev = (long)(await Ok(await c.GetAsync(V26)))["matrix_revision"]!;
        Assert.Equal(HttpStatusCode.Conflict, (await c.PutAsJsonAsync($"{V26}/roles/batch", new { base_revision = rev + 99, roles = new[] { new { key, matrix = new { } } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"{V26}/roles/batch", new { roles = new[] { new { key = "owner", matrix = new { } } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync($"{V26}/roles/batch", new { roles = new[] { new { key = "no_such_role", matrix = new { } } } })).StatusCode);
        var batch = await Ok(await c.PutAsJsonAsync($"{V26}/roles/batch", new { base_revision = rev, roles = new[] { new { key, matrix = new { } } } }));
        Assert.True((bool)batch["saved"]!);

        // User archive releases branch and role; then both can be deleted
        await Ok(await c.DeleteAsync($"{V26}/users/{uid}"));
        Assert.NotNull(await fx.Sql(db => db.Users.Where(u => u.Id == uid).Select(u => u.DeletedAt).SingleAsync()));
        Assert.Equal(HttpStatusCode.NotFound, (await c.DeleteAsync($"{V26}/users/{uid}")).StatusCode);
        await Ok(await c.DeleteAsync($"{V26}/roles/{key}"));
        await Ok(await c.DeleteAsync($"{V26}/branches/{bid}"));
        Assert.False(await fx.Sql(db => db.Branches.AnyAsync(b => b.Id == bid)));

        // Isolation: remove the archived identity (and its synced staff row) so legacy-import counts in other tests stay exact.
        await fx.Sql(async db =>
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM staff WHERE phone = {phone}");
            await db.Users.IgnoreQueryFilters().Where(u => u.Id == uid).ExecuteDeleteAsync();
            return 0;
        });
    }
}
