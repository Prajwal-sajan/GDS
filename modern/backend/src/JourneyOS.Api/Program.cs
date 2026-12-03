using System.Security.Claims;
using System.Threading.RateLimiting;
using JourneyOS.Api.Admin;
using JourneyOS.Api.Caching;
using JourneyOS.Api.Import;
using JourneyOS.Api.Inventory;
using JourneyOS.Api.Outbox;
using JourneyOS.Api.Persistence;
using JourneyOS.Api.RedBus;
using JourneyOS.Api.Security;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<JourneyOS.Api.Security.StepUpService>();
builder.Services.AddScoped<TenantContext>();
builder.Services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
builder.Services.AddDbContext<GdsDbContext>((sp, o) => o.UseNpgsql(cfg.GetConnectionString("Postgres"))
    .AddInterceptors(sp.GetServices<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor>())); // test/diagnostic hook

// Redis is optional at runtime: the app starts and serves correct (uncached) data when it is down.
builder.Services.AddSingleton(sp =>
{
    var cs = cfg.GetConnectionString("Redis");
    if (string.IsNullOrWhiteSpace(cs)) return new RedisConnection(null);
    var options = ConfigurationOptions.Parse(cs);
    options.AbortOnConnectFail = false;
    options.ConnectTimeout = 2000;
    options.SyncTimeout = 1000;
    options.AsyncTimeout = 1000;
    return new RedisConnection(ConnectionMultiplexer.Connect(options));
});
builder.Services.AddSingleton<IGdsCache, RedisGdsCache>();

// H-15 observability: OTel metrics (ASP.NET Core, HttpClient, runtime, JourneyOS.Gds) + traces (ASP.NET Core, HttpClient, Npgsql).
// OTLP export is enabled only when OTEL_EXPORTER_OTLP_ENDPOINT is configured; Prometheus scrape only when Observability:Prometheus=true.
var otlp = !string.IsNullOrWhiteSpace(cfg["OTEL_EXPORTER_OTLP_ENDPOINT"]);
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("journeyos-gds-api", serviceVersion: typeof(Program).Assembly.GetName().Version?.ToString()))
    .WithMetrics(m =>
    {
        m.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddRuntimeInstrumentation()
         .AddMeter(JourneyOS.Api.Observability.GdsMetrics.MeterName);
        m.AddPrometheusExporter(); // in-memory only; exposed solely when the scrape endpoint is mapped below
        if (otlp) m.AddOtlpExporter();
    })
    .WithTracing(t =>
    {
        t.AddAspNetCoreInstrumentation(o => o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health") && !ctx.Request.Path.StartsWithSegments("/metrics"))
         .AddHttpClientInstrumentation().AddSource("Npgsql");
        if (otlp) t.AddOtlpExporter();
    });

builder.Services.Configure<InventoryOptions>(cfg.GetSection("Inventory"));
builder.Services.Configure<OutboxOptions>(cfg.GetSection("Outbox"));
builder.Services.AddScoped<InventoryService>();
builder.Services.AddScoped<RedBusQueryService>();
builder.Services.AddScoped<OutboxWriter>();
builder.Services.AddScoped<RedBusNotifier>();
builder.Services.AddScoped<LegacyImporter>();
builder.Services.AddScoped<JourneyOS.Api.Operations.OperationsService>();
builder.Services.AddScoped<JourneyOS.Api.Operations.RouteEditService>();
builder.Services.AddScoped<JourneyOS.Api.Admin.PayrollService>();
builder.Services.AddScoped<JourneyOS.Api.Accounts.ReconciliationService>();
builder.Services.AddScoped<JourneyOS.Api.Crm.CrmService>();
builder.Services.AddScoped<JourneyOS.Api.Reports.ReportsService>();
builder.Services.AddScoped<JourneyOS.Api.Reports.ReportSuiteService>();
builder.Services.AddScoped<JourneyOS.Api.Sarathi.SarathiService>();
builder.Services.AddScoped<IamService>();
builder.Services.AddScoped<TenantAdminService>();
builder.Services.AddSingleton<JourneyOS.Api.Realtime.ITripEvents, JourneyOS.Api.Realtime.SignalRTripEvents>();
var signalR = builder.Services.AddSignalR();
// Multi-node: fan realtime events out through Redis. Off by default (single node); events are refetch hints only,
// so a Redis outage degrades to "no live push" — never to wrong data.
if (cfg.GetValue<bool>("Realtime:RedisBackplane") && cfg.GetConnectionString("Redis") is { Length: > 0 } rcs)
    signalR.AddStackExchangeRedis(rcs, o => { o.Configuration.ChannelPrefix = RedisChannel.Literal("journeyos-rt"); o.Configuration.AbortOnConnectFail = false; });
// Fail-closed outbound guard on EVERY HttpClient (OTA callbacks, Meta/WhatsApp, anything added later). See ExternalDelivery.
builder.Services.AddTransient<JourneyOS.Api.Outbox.ExternalDeliveryGuardHandler>();
builder.Services.ConfigureHttpClientDefaults(b => b.AddHttpMessageHandler<JourneyOS.Api.Outbox.ExternalDeliveryGuardHandler>());
builder.Services.AddHttpClient<RedBusCallbackClient>(c => c.Timeout = TimeSpan.FromSeconds(cfg.GetValue("Outbox:TimeoutSeconds", 15)));
builder.Services.AddSingleton<OutboxDispatcher>();
builder.Services.AddSingleton<HoldExpirySweeper>();
builder.Services.AddSingleton<JourneyOS.Api.Operations.RouteBlockReleaser>();
if (cfg.GetValue("Workers:Enabled", true))
{
    builder.Services.AddHostedService(sp => sp.GetRequiredService<OutboxDispatcher>());
    builder.Services.AddHostedService(sp => sp.GetRequiredService<HoldExpirySweeper>());
    builder.Services.AddHostedService(sp => sp.GetRequiredService<JourneyOS.Api.Operations.RouteBlockReleaser>());
}

builder.Services.AddAuthentication(AdminKeyHandler.Scheme)
    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, AdminKeyHandler>(AdminKeyHandler.Scheme, null);
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.IntegrationRead, p => p.RequireRole("owner", "admin", "accounts", "ops", "viewer"))
    .AddPolicy(Policies.IntegrationWrite, p => p.RequireRole("owner", "admin"))
    .AddPolicy(Policies.Operations, p => p.RequireRole("owner", "admin", "ops"))
    .AddPolicy(Policies.Accounts, p => p.RequireRole("owner", "admin", "accounts"))
    .AddPolicy(Policies.Crm, p => p.RequireRole("owner", "admin", "ops"))
    .AddPolicy(Policies.Reports, p => p.RequireRole("owner", "admin", "accounts", "ops", "viewer"))
    .AddPolicy(Policies.Iam, p => p.RequireRole("owner", "admin"))
    .AddPolicy(Policies.Self, p => p.RequireAuthenticatedUser())
    .AddPolicy(Policies.AgentSelf, p => p.RequireRole("agent").RequireClaim("phone"));

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("redbus", http => RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = cfg.GetValue("RedBus:RatePerMinute", 600), Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("login", http => RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = cfg.GetValue("Auth:LoginPerMinute", 20), Window = TimeSpan.FromMinutes(1) }));
});
builder.Services.AddHealthChecks();

// Behind a load balancer the TCP peer is the LB, not the client. Client IP (rate limits, RedBus IP allow-list) is taken from
// X-Forwarded-For ONLY when the peer is inside Network:TrustedProxies (CIDRs, e.g. the VPC/ALB subnets). Nothing is trusted
// by default (framework default would trust loopback), so a direct caller can never spoof its address.
builder.Services.AddOptions<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>().Configure<IConfiguration>((o, c) =>
{
    o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
    foreach (var cidr in c.GetSection("Network:TrustedProxies").Get<string[]>() ?? [])
        o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
});

var app = builder.Build();

// ---------- CLI: read-only integrity verification (post-deploy, post-restore, post-load-test) ----------
if (args.Length > 0 && args[0] == "verify-integrity")
{
    using var scope = app.Services.CreateScope();
    var report = await JourneyOS.Api.Persistence.IntegrityCheck.RunAsync(scope.ServiceProvider.GetRequiredService<GdsDbContext>());
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(report));
    Environment.ExitCode = report.Violations == 0 ? 0 : 3;
    return;
}

// ---------- CLI: migrations / legacy import ----------
if (args.Length > 0 && args[0] is "migrate" or "import-legacy" or "invite-user" or "tenant-create" or "tenant-suspend" or "tenant-resume" or "repair-legacy-money")
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<GdsDbContext>();
    await db.Database.MigrateAsync();
    if (args[0] == "migrate" && cfg["Database:AppRole"] is { Length: > 0 } appRole)
    {
        // Cloud: the API/worker connect as a DML-only role; only this one-off task holds schema-owner credentials.
        await JourneyOS.Api.Persistence.AppDatabaseRole.EnsureAsync(db, appRole,
            cfg["Database:AppRolePassword"] ?? throw new ArgumentException("Database:AppRolePassword is required with Database:AppRole"));
        Console.WriteLine($"Application role '{appRole}' ensured (DML only).");
    }
    var tenants = scope.ServiceProvider.GetRequiredService<TenantAdminService>();
    var cliActor = "cli:" + Environment.UserName;
    if (args[0] == "tenant-create")
    {
        if (args.Length < 6) throw new ArgumentException("usage: tenant-create <code> <name> <operatorId> <ownerPhone> <ownerName>");
        var c = await tenants.CreateAsync(args[1], args[2], long.Parse(args[3]), args[4], args[5], cliActor);
        Console.WriteLine($"Tenant {c.Code} (id {c.TenantId}) created. Owner invite code: {c.InviteCode} (expires {c.InviteExpiresAt:u}).");
    }
    if (args[0] == "tenant-suspend")
    {
        if (args.Length < 3) throw new ArgumentException("usage: tenant-suspend <code> <reason>");
        Console.WriteLine($"Suspended {args[1]}; {await tenants.SuspendAsync(args[1], string.Join(' ', args[2..]), cliActor)} session(s) revoked.");
    }
    if (args[0] == "tenant-resume")
    {
        if (args.Length < 2) throw new ArgumentException("usage: tenant-resume <code>");
        await tenants.ResumeAsync(args[1], cliActor);
        Console.WriteLine($"Resumed {args[1]}.");
    }
    if (args[0] == "invite-user")
    {
        // Break-glass / first-owner bootstrap: prints a one-time code to the operator console. Requires server access.
        if (args.Length < 3) throw new ArgumentException("usage: invite-user <tenantCode> <phone>");
        var tid = await db.Tenants.Where(t => t.Code == args[1]).Select(t => (long?)t.Id).FirstOrDefaultAsync() ?? throw new ArgumentException("Unknown tenant");
        scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tid;
        var uid = await db.Users.Where(u => u.Phone == args[2]).Select(u => (long?)u.Id).FirstOrDefaultAsync() ?? throw new ArgumentException("Unknown user phone");
        var (code, exp) = await scope.ServiceProvider.GetRequiredService<IamService>().InviteAsync(uid, "cli", "owner");
        Console.WriteLine($"Invite code for {args[2]}: {code} (expires {exp:u}). Redeem at sign-in → Activate with invite code.");
    }
    if (args[0] == "repair-legacy-money")
    {
        // Audit A-05/A-06 upgrade step for databases imported before the fix. Idempotent; one transaction; audited.
        if (args.Length < 2) throw new ArgumentException("usage: repair-legacy-money <tenantCode>");
        var tid = await db.Tenants.Where(t => t.Code == args[1]).Select(t => (long?)t.Id).FirstOrDefaultAsync() ?? throw new ArgumentException("Unknown tenant");
        scope.ServiceProvider.GetRequiredService<TenantContext>().TenantId = tid;
        var (gst, refunds) = await LegacyImporter.RepairLegacyMoneyAsync(db, cliActor);
        Console.WriteLine($"Tenant {args[1]}: GST restored on {gst} passenger row(s); {refunds} legacy refund obligation(s) created.");
    }
    if (args[0] == "import-legacy")
    {
        var path = args.ElementAtOrDefault(1) ?? throw new ArgumentException("usage: import-legacy <db.json> [tenantCode] [fromDate] [redbusOperatorCode]");
        var report = await scope.ServiceProvider.GetRequiredService<LegacyImporter>().ImportAsync(path, args.ElementAtOrDefault(2) ?? "demo",
            args.ElementAtOrDefault(3) is { } d ? DateOnly.Parse(d) : DateOnly.FromDateTime(DateTime.UtcNow), args.ElementAtOrDefault(4));
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(report));
    }
    return;
}

if (cfg.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<GdsDbContext>().Database.MigrateAsync();
}

app.UseForwardedHeaders();
// Behind CloudFront -> ALB the X-Forwarded-For hop the app trusts is the CloudFront edge, not the viewer. When
// Network:ClientIpHeader is set (e.g. CloudFront-Viewer-Address "ip:port"), take the client IP from it — but ONLY when the
// TCP peer is a trusted proxy (the ALB), so a direct caller can never spoof it. Unset locally: behaviour unchanged.
if (cfg["Network:ClientIpHeader"] is { Length: > 0 } clientIpHeader)
{
    var trusted = (cfg.GetSection("Network:TrustedProxies").Get<string[]>() ?? []).Select(System.Net.IPNetwork.Parse).ToArray();
    app.Use((ctx, next) =>
    {
        var peer = ctx.Connection.RemoteIpAddress;
        if (JourneyOS.Api.Security.ClientIp.FromHeader(ctx.Request.Headers[clientIpHeader].ToString(), peer, trusted) is { } ip)
            ctx.Connection.RemoteIpAddress = ip;
        return next(ctx);
    });
}
app.UseMiddleware<JourneyOS.Api.Security.RequestHardeningMiddleware>();
app.UseExceptionHandler(e => e.Run(async ctx =>
{
    var ex = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
    static bool StoreDown(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is Npgsql.NpgsqlException or System.Net.Sockets.SocketException or TimeoutException) return true;
        return false;
    }
    // DEF-012: a constraint/concurrency rejection is a conflict, not an outage. Reporting it as 503 "store unavailable"
    // makes partners retry blindly and pages on-call for a non-incident.
    static string? Conflict(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is Npgsql.PostgresException pg && pg.SqlState is "23505" or "23P01" or "40001" or "40P01") return pg.SqlState;
        return null;
    }
    var (status, code, msg) = ex switch
    {
        GdsException g => (g.HttpStatus, g.Code, g.Message),
        BadHttpRequestException b => (400, "BAD_REQUEST", b.Message),
        FormatException => (400, "BAD_REQUEST", "Invalid date or number format"),
        _ when Conflict(ex) is { } st => (409, "CONFLICT", st is "23505" or "23P01"
            ? "The change conflicts with a concurrent update; reload and try again" : "Concurrent update detected; no change was committed. Retry"),
        _ when StoreDown(ex) => (503, "STORE_UNAVAILABLE", "Booking store temporarily unavailable; no change was committed"),
        _ => (500, "INTERNAL", "Unexpected error"),
    };
    if (status >= 500) ctx.RequestServices.GetRequiredService<ILogger<Program>>().LogError(ex, "Request failed");
    // One structured line per rejected request -> CloudWatch metric filter (dimension Code). Route TEMPLATE only: no PNRs,
    // phone numbers or names reach the logs.
    var route = (ctx.GetEndpoint() as Microsoft.AspNetCore.Routing.RouteEndpoint)?.RoutePattern.RawText ?? "?";
    ctx.RequestServices.GetRequiredService<ILogger<Program>>().LogWarning("gds_error {Code} {Status} {Route}", code, status, route);
    JourneyOS.Api.Observability.GdsMetrics.Errors.Add(1, new KeyValuePair<string, object?>("code", code), new KeyValuePair<string, object?>("status", status));
    ctx.Response.StatusCode = status;
    await ctx.Response.WriteAsJsonAsync(new RbError("FAILED", code, msg));
}));

app.UseAuthentication();

// Tenant resolution: RedBus inbound → configured tenant; admin API → authenticated key's tenant.
var redbusPrefix = cfg["RedBus:PathPrefix"] ?? "/redbus";
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path;
    string? code = null;
    if (path.StartsWithSegments(redbusPrefix)) code = cfg["RedBus:TenantCode"];
    else if (path.StartsWithSegments("/api/admin")) code = ctx.User.FindFirstValue("tenant");
    if (code is not null)
    {
        var db = ctx.RequestServices.GetRequiredService<GdsDbContext>();
        var t = await db.Tenants.Where(t => t.Code == code).Select(t => new { t.Id, t.SuspendedAt }).FirstOrDefaultAsync();
        if (t is null) { ctx.Response.StatusCode = 503; await ctx.Response.WriteAsJsonAsync(new RbError("FAILED", "TENANT_NOT_CONFIGURED", "Tenant not configured")); return; }
        if (t.SuspendedAt is not null) { ctx.Response.StatusCode = 403; await ctx.Response.WriteAsJsonAsync(new RbError("FAILED", "TENANT_SUSPENDED", "Operator account is suspended")); return; }
        ctx.RequestServices.GetRequiredService<TenantContext>().TenantId = t.Id;
    }
    await next();
});
app.UseAuthorization();
app.UseRateLimiter();
app.UseMiddleware<JourneyOS.Api.Security.AuditTrailMiddleware>();

app.MapHealthChecks("/health/live");
// Scrape endpoint is authenticated (Prometheus: `authorization`/`http_headers` with an X-Admin-Key of role viewer+).
if (app.Configuration.GetValue<bool>("Observability:Prometheus")) app.MapPrometheusScrapingEndpoint("/metrics").RequireAuthorization(Policies.Reports);
app.MapGet("/health/ready", async (GdsDbContext db, IGdsCache cache) =>
{
    var pg = await db.Database.CanConnectAsync();
    return Results.Json(new { postgres = pg, redis = cache.IsConnected, degraded = !cache.IsConnected }, statusCode: pg ? 200 : 503);
});
app.MapRedBus(redbusPrefix).RequireRateLimiting("redbus");
app.MapAdmin();
JourneyOS.Api.Admin.OperationsEndpoints.MapOperations(app);
JourneyOS.Api.Admin.BusinessEndpoints.MapBusiness(app);
JourneyOS.Api.Admin.ScheduleEndpoints.MapSchedules(app);
JourneyOS.Api.Admin.ScheduleManageEndpoints.MapScheduleManage(app);
JourneyOS.Api.Admin.TripOpsEndpoints.MapTripOps(app);
JourneyOS.Api.Admin.TripSheetEndpoints.MapTripSheets(app);
JourneyOS.Api.Admin.CrmBookingEndpoints.MapCrmBooking(app);
JourneyOS.Api.Admin.ScheduleSeatLayoutEndpoints.MapScheduleSeatLayout(app);
JourneyOS.Api.Admin.ScheduleInsightsEndpoints.MapScheduleInsights(app);
JourneyOS.Api.Admin.BookingActionsEndpoints.MapBookingActions(app);
JourneyOS.Api.Admin.LoyaltyUpgradeEndpoints.MapLoyaltyUpgrades(app);
JourneyOS.Api.Admin.CoachEndpoints.MapCoaches(app);
JourneyOS.Api.Admin.PickupChartImportEndpoints.MapPickupChartImport(app);
JourneyOS.Api.Admin.VehicleDetailEndpoints.MapVehicleDetail(app);
JourneyOS.Api.Admin.RouteEndpoints.MapRouteList(app);
JourneyOS.Api.Admin.FleetEndpoints.MapFleetLists(app);
JourneyOS.Api.Admin.PayrollEndpoints.MapPayroll(app);
app.MapHub<JourneyOS.Api.Realtime.OpsHub>("/hubs/ops");

app.Run();

public partial class Program;
