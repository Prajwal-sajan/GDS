using System.Text.Json;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace JourneyOS.Api.Import;

/// <summary>
/// Idempotent, non-destructive import of the legacy JSON store (data/db.json) into PostgreSQL for a
/// development / cutover-rehearsal tenant. Master data is upserted; trips from <c>fromDate</c> onward
/// are imported with their confirmed seats so availability is truthful. The legacy file is only read.
/// </summary>
public sealed class LegacyImporter(GdsDbContext db, TenantContext tenantCtx, ILogger<LegacyImporter> log)
{
    public sealed record Report(int Cities, int Coaches, int Routes, int Trips, int Bookings, int Passengers, int SkippedConflicts);

    public async Task<Report> ImportAsync(string path, string tenantCode, DateOnly fromDate, string? redbusOperatorCode)
    {
        using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(path));
        var root = doc.RootElement;
        var op = root.GetProperty("_meta").GetProperty("operator");

        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Code == tenantCode);
        if (tenant is null)
        {
            tenant = new Tenant { Code = tenantCode, Name = Str(op, "operator_name") ?? tenantCode, OperatorId = op.GetProperty("operator_id").GetInt64() };
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync();
        }
        tenantCtx.TenantId = tenant.Id;
        if (redbusOperatorCode is not null && !await db.OtaProviders.AnyAsync())
            db.OtaProviders.Add(new OtaProviderConfig { TenantId = tenant.Id, Provider = "REDBUS", OperatorCode = redbusOperatorCode, OutboundEnabled = false });

        // Cities
        var existingCities = await db.Cities.Select(c => c.Id).ToHashSetAsync();
        var cityCount = 0;
        foreach (var c in root.GetProperty("cities").EnumerateArray())
        {
            var id = c.GetProperty("id").GetInt64();
            if (existingCities.Contains(id)) continue;
            db.Cities.Add(new City { Id = id, TenantId = tenant.Id, Name = Str(c, "name")!, State = Str(c, "state"), Lat = Dec(c, "lat"), Lng = Dec(c, "lng") });
            cityCount++;
        }

        // Coach templates
        var existingCoaches = await db.CoachTemplates.Select(c => c.Id).ToHashSetAsync();
        var coachCount = 0;
        foreach (var c in root.GetProperty("coaches").EnumerateArray())
        {
            var id = c.GetProperty("id").GetInt64();
            if (existingCoaches.Contains(id))
            {
                if (await db.CoachTemplates.FirstOrDefaultAsync(x => x.Id == id) is { } ex) ApplyCoach(ex, c);
                continue;
            }
            var busType = Str(c, "bus_type") ?? "";
            var t = new CoachTemplate
            {
                Id = id, TenantId = tenant.Id, Name = Str(c, "name") ?? "", BusType = busType, Pattern = Str(c, "pattern") ?? "",
                IsAc = busType.Contains("A/C", StringComparison.OrdinalIgnoreCase) && !busType.Contains("Non", StringComparison.OrdinalIgnoreCase),
            };
            ApplyCoach(t, c);
            foreach (var deck in c.GetProperty("layout").GetProperty("decks").EnumerateArray())
            {
                var deckName = Str(deck, "deck") ?? "LOWER";
                var seats = deck.GetProperty("seats").EnumerateArray().ToList();
                var maxCol = seats.Max(s => s.GetProperty("col").GetInt32());
                foreach (var s in seats)
                {
                    var col = s.GetProperty("col").GetInt32();
                    t.Seats.Add(new CoachSeat
                    {
                        Code = Str(s, "code")!, Deck = deckName, Row = s.GetProperty("row").GetInt32(), Col = col,
                        Width = Int(s, "w") ?? 1, Length = Int(s, "h") ?? 1, SeatType = Str(s, "type") ?? "seater", IsWindow = col == 0 || col == maxCol,
                    });
                }
            }
            db.CoachTemplates.Add(t);
            coachCount++;
        }
        await db.SaveChangesAsync();

        // Routes
        var existingRoutes = await db.Routes.Select(r => r.Id).ToHashSetAsync();
        var routeCount = 0;
        var routeSeatBlocks = new Dictionary<long, List<string>>();
        foreach (var r in root.GetProperty("routes").EnumerateArray())
        {
            var id = r.GetProperty("id").GetInt64();
            routeSeatBlocks[id] = r.TryGetProperty("seat_blocks", out var sb)
                ? sb.EnumerateArray().Where(b => b.GetProperty("from").ValueKind == JsonValueKind.Null).SelectMany(b => b.GetProperty("seats").EnumerateArray().Select(x => x.GetString()!)).ToList()
                : [];
            if (existingRoutes.Contains(id))
            {
                // Backfill the legacy header fields on routes imported before they were modelled (idempotent).
                var existing = await db.Routes.Include(x => x.Stages).FirstAsync(x => x.Id == id);
                ApplyHeader(existing, r);
                foreach (var s in r.GetProperty("stages").EnumerateArray())
                    if (existing.Stages.FirstOrDefault(x => x.Id == s.GetProperty("id").GetInt64()) is { } st) ApplyMetro(st, s);
                continue;
            }
            var route = new Route
            {
                Id = id, TenantId = tenant.Id, ServiceNumber = Str(r, "service_number") ?? id.ToString(), Name = Str(r, "name") ?? "",
                CoachTemplateId = r.GetProperty("coach_template_id").GetInt64(), DepartureTime = TimeOnly.Parse(Str(r, "departure_time")!),
                Status = Str(r, "status") ?? "active",
            };
            ApplyHeader(route, r);
            var seqByCity = new Dictionary<long, int>();
            foreach (var v in r.GetProperty("via_cities").EnumerateArray().OrderBy(v => v.GetProperty("order").GetInt32()))
            {
                var seq = v.GetProperty("order").GetInt32();
                var cityId = v.GetProperty("city_id").GetInt64();
                seqByCity[cityId] = seq;
                route.Stops.Add(new RouteStop { Sequence = seq, CityId = cityId, Day = Int(v, "day") ?? 1, Time = TimeOnly.Parse(Str(v, "time")!) });
            }
            var primeSeen = new HashSet<(long, string)>();
            foreach (var s in r.GetProperty("stages").EnumerateArray())
            {
                var type = Str(s, "type");
                if (type is not ("pickup" or "drop")) continue; // meal/rest "break" stops: not boarding inventory (tracked as parity gap)
                var cityId = s.GetProperty("city_id").GetInt64();
                if (!seqByCity.TryGetValue(cityId, out var seq)) { log.LogWarning("Stage {Id} city not on route {Route}", s.GetProperty("id"), id); continue; }
                var kind = type;
                var stage = new RouteStage
                {
                    Id = s.GetProperty("id").GetInt64(), CityId = cityId, StopSequence = seq, Kind = kind, Name = Str(s, "name") ?? "",
                    Address = Str(s, "address"), Landmark = Str(s, "landmark"), ContactNumber = Str(s, "contact_number"),
                    Lat = Dec(s, "lat"), Lng = Dec(s, "lng"), Day = Int(s, "day") ?? 1, Time = TimeOnly.Parse(Str(s, "time")!),
                    Prime = primeSeen.Add((cityId, kind)), // legacy has no prime flag: first stage per city/kind
                };
                ApplyMetro(stage, s);
                route.Stages.Add(stage);
            }
            foreach (var f in r.GetProperty("fares").EnumerateArray())
            {
                if (!seqByCity.TryGetValue(f.GetProperty("from_city_id").GetInt64(), out var a) || !seqByCity.TryGetValue(f.GetProperty("to_city_id").GetInt64(), out var b) || a >= b) continue;
                route.Fares.Add(new RouteFare { FromSequence = a, ToSequence = b, Seater = Dec(f, "seater") ?? 0, SleeperLower = Dec(f, "sleeper_lower") ?? 0, SleeperUpper = Dec(f, "sleeper_upper") ?? 0 });
            }
            if (r.TryGetProperty("refund_slabs", out var slabs))
                foreach (var s in slabs.EnumerateArray())
                    route.RefundSlabs.Add(new RefundSlab { HoursBefore = s.GetProperty("hours_before").GetInt32(), RefundPercent = s.GetProperty("refund_pct").GetDecimal() });
            if (r.TryGetProperty("seat_fare_rules", out var rules))
                foreach (var s in rules.EnumerateArray())
                    route.SeatFareRules.Add(new SeatFareRule
                    {
                        Kind = Str(s, "kind") ?? "amount", Label = Str(s, "label") ?? "", Value = Dec(s, "value") ?? 0,
                        Seats = s.GetProperty("seats").EnumerateArray().Select(x => x.GetString()!).ToArray(),
                        Days = s.TryGetProperty("days", out var d) ? d.EnumerateArray().Select(x => x.ToString()).ToArray() : [],
                    });
            db.Routes.Add(route);
            routeCount++;
        }
        await db.SaveChangesAsync();

        // Vehicles & staff
        var existingVehicles = await db.Vehicles.Select(v => v.Id).ToHashSetAsync();
        foreach (var v in root.GetProperty("vehicles").EnumerateArray())
        {
            var id = v.GetProperty("id").GetInt64();
            if (existingVehicles.Contains(id))
            {
                if (await db.Vehicles.FirstOrDefaultAsync(x => x.Id == id) is { } ex) ApplyVehicle(ex, v);
                continue;
            }
            var nv = new Vehicle
            {
                Id = id, TenantId = tenant.Id, RegistrationNumber = Str(v, "registration_number")!, CoachTemplateId = v.TryGetProperty("coach_template_id", out var ct) && ct.ValueKind == JsonValueKind.Number ? ct.GetInt64() : null,
                Status = Str(v, "status") ?? "active", ModelName = Str(v, "model_name"), ManufactureYear = Int(v, "manufacture_year"), OwnershipType = Str(v, "ownership_type"),
                PhoneNumber = Str(v, "phone_number"), GpsEnabled = v.TryGetProperty("gps_enabled", out var g) && g.ValueKind == JsonValueKind.True,
                InsuranceExpiry = Date(v, "insurance_expiry"), PermitExpiry = Date(v, "permit_expiry"), FitnessExpiry = Date(v, "fitness_expiry"), PucExpiry = Date(v, "puc_expiry"),
            };
            ApplyVehicle(nv, v);
            db.Vehicles.Add(nv);
        }
        var existingStaff = await db.Staff.Select(v => v.Id).ToHashSetAsync();
        foreach (var s in root.GetProperty("staff").EnumerateArray())
        {
            var id = s.GetProperty("id").GetInt64();
            if (existingStaff.Contains(id))
            {
                if (await db.Staff.FirstOrDefaultAsync(x => x.Id == id) is { } ex) { ex.Email = Str(s, "email"); ex.BloodGroup = Str(s, "blood_group"); ex.JoiningDate = Date(s, "joining_date"); }
                continue;
            }
            db.Staff.Add(new Staff
            {
                Email = Str(s, "email"), BloodGroup = Str(s, "blood_group"), JoiningDate = Date(s, "joining_date"),
                Id = id, TenantId = tenant.Id, Name = Str(s, "name") ?? "", Phone = Str(s, "phone") ?? "", Role = Str(s, "role") ?? "driver", Status = Str(s, "status") ?? "active",
                Designation = Str(s, "designation"), LicenseNumber = Str(s, "license_number"), LicenseExpiry = Date(s, "license_expiry"),
                SalaryType = Str(s, "salary_type"), SalaryAmount = Dec(s, "salary_amount"), BataPerTrip = Dec(s, "bata_per_trip"),
            });
        }
        await db.SaveChangesAsync();
        var vehicleIds = await db.Vehicles.Select(v => v.Id).ToHashSetAsync();
        var staffIds = await db.Staff.Select(v => v.Id).ToHashSetAsync();
        var pendingAssignments = new List<TripAssignment>();

        // Trips + live inventory
        var routes = await db.Routes.Include(r => r.Stops).Include(r => r.Stages).Include(r => r.CoachTemplate!).ThenInclude(c => c.Seats).ToDictionaryAsync(r => r.Id);
        var existingTrips = await db.Trips.Select(t => t.Id).ToHashSetAsync();
        var now = DateTime.UtcNow;
        int tripCount = 0, bookingCount = 0, paxCount = 0, skipped = 0;
        var newTrips = new HashSet<long>();
        var pendingBlocks = new List<SeatAllocation>();
        foreach (var s in root.GetProperty("schedules").EnumerateArray())
        {
            var id = s.GetProperty("id").GetInt64();
            var date = DateOnly.Parse(Str(s, "travel_date")!);
            if (date < fromDate || existingTrips.Contains(id)) continue;
            var routeId = s.GetProperty("route_id").GetInt64();
            if (!routes.TryGetValue(routeId, out var route)) continue;
            var active = Str(s, "status") == "active" && s.GetProperty("is_active").GetBoolean();
            var trip = new Trip { Id = id, TenantId = tenant.Id, RouteId = routeId, TravelDate = date, Status = active ? "active" : "cancelled",
                Bookable = active && !(s.TryGetProperty("manually_disabled", out var md) && md.GetBoolean()) };
            db.Trips.Add(trip);
            newTrips.Add(id);
            if (s.TryGetProperty("vehicle_id", out var vid) && vid.ValueKind == JsonValueKind.Number && vehicleIds.Contains(vid.GetInt64()))
                pendingAssignments.Add(new TripAssignment { TenantId = tenant.Id, TripId = id, Kind = "vehicle", VehicleId = vid.GetInt64(), Role = "vehicle", AssignedAt = now });
            if (s.TryGetProperty("crew", out var crew))
            {
                var n = new Dictionary<string, int>();
                foreach (var c in crew.EnumerateArray())
                {
                    var sid = c.GetProperty("staff_id").GetInt64();
                    if (!staffIds.Contains(sid)) continue;
                    var role = Str(c, "role") ?? "Crew";
                    n[role] = n.GetValueOrDefault(role) + 1;
                    pendingAssignments.Add(new TripAssignment { TenantId = tenant.Id, TripId = id, Kind = "staff", StaffId = sid, Role = n[role] == 1 ? role : $"{role} {n[role]}", AssignedAt = now });
                }
            }
            var last = route.Stops.Max(x => x.Sequence);
            var blocked = routeSeatBlocks.GetValueOrDefault(routeId) ?? [];
            if (s.TryGetProperty("seat_blocks", out var sbs))
                blocked = blocked.Concat(sbs.EnumerateArray().SelectMany(b => b.TryGetProperty("seats", out var x) ? x.EnumerateArray().Select(y => y.GetString()!) : [])).ToList();
            foreach (var code in blocked.Distinct())
            {
                var seat = route.CoachTemplate!.Seats.FirstOrDefault(x => x.Code == code);
                if (seat is null) continue;
                pendingBlocks.Add(new SeatAllocation { TenantId = tenant.Id, TripId = id, CoachSeatId = seat.Id, SeatCode = code, FromSeq = 0, ToSeq = last, Kind = AllocationKind.Blocked, Reason = "legacy_block", CreatedAt = now });
            }
            tripCount++;
        }
        // seat_allocations → trips FK is SQL-only, so EF cannot order these inserts: save trips first.
        await db.SaveChangesAsync();
        db.SeatAllocations.AddRange(pendingBlocks);
        db.TripAssignments.AddRange(pendingAssignments);
        await db.SaveChangesAsync();

        var existingPnrs = await db.Bookings.Select(b => b.Pnr).ToHashSetAsync();
        foreach (var b in root.GetProperty("bookings").EnumerateArray())
        {
            var tripId = b.GetProperty("schedule_id").GetInt64();
            var legacyStatus = Str(b, "status");
            if (!newTrips.Contains(tripId) || legacyStatus is not ("confirmed" or "cancelled")) continue;
            var cancelled = legacyStatus == "cancelled";
            var pnr = Str(b, "pnr")!;
            if (existingPnrs.Contains(pnr)) continue;
            var route = routes[b.GetProperty("route_id").GetInt64()];
            var bpId = b.GetProperty("boarding_stage_id").GetInt64();
            var dpId = b.GetProperty("dropping_stage_id").GetInt64();
            var bp = route.Stages.FirstOrDefault(x => x.Id == bpId);
            var dp = route.Stages.FirstOrDefault(x => x.Id == dpId);
            if (bp is null || dp is null || bp.StopSequence >= dp.StopSequence) { skipped++; continue; }
            var fare = b.GetProperty("fare");
            var contact = b.GetProperty("contact");
            var booking = new Booking
            {
                TenantId = tenant.Id, Pnr = pnr, TripId = tripId, Channel = Str(b, "channel") ?? Str(b, "source") ?? "legacy", Status = cancelled ? "CANCELLED" : "CONFIRMED",
                BoardingStageId = bp.Id, DroppingStageId = dp.Id, FromSeq = bp.StopSequence, ToSeq = dp.StopSequence,
                ContactMobile = Str(contact, "phone"), ContactEmail = Str(contact, "email"), TotalFare = Dec(fare, "total") ?? 0,
                CancellationPolicy = Inventory.CancellationPolicy.FromRefundSlabs(await db.RefundSlabs.Where(x => x.RouteId == route.Id).ToListAsync()),
                DateOfIssue = DateTime.Parse(Str(b, "booked_at") ?? Str(b, "created_at")!).ToUniversalTime(),
                BookedBy = b.TryGetProperty("booked_by", out var bb) && bb.ValueKind == JsonValueKind.Object ? Str(bb, "name") : null,
                AgentPhone = Str(b, "agent_phone"),
            };
            var first = true;
            foreach (var p in b.GetProperty("passengers").EnumerateArray())
            {
                if (Str(p, "status") == "cancelled" && !cancelled) continue;
                var seat = route.CoachTemplate!.Seats.FirstOrDefault(x => x.Code == Str(p, "seat"));
                if (seat is null) continue;
                booking.Passengers.Add(new BookingPassenger
                {
                    CoachSeatId = seat.Id, SeatCode = seat.Code, Name = Str(p, "name") ?? "", Age = Int(p, "age") ?? 0, Gender = Str(p, "gender") ?? "",
                    Fare = Dec(p, "fare") ?? 0, BaseFare = Dec(p, "fare") ?? 0, IsPrimary = first, Mobile = first ? booking.ContactMobile : null,
                    BoardingStatus = Str(p, "status") switch { "dropped" => "Boarded", "no_show" => "No-Show", _ => "Yet-To-Board" },
                    Status = cancelled ? "CANCELLED" : "CONFIRMED",
                });
                first = false;
            }
            if (booking.Passengers.Count == 0) continue;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.Bookings.Add(booking);
                await db.SaveChangesAsync();
                db.BookingFinances.Add(new BookingFinance
                {
                    BookingId = booking.Id, NetFare = Dec(fare, "net"), Gst = Dec(fare, "gst"),
                    OtaCommission = Dec(fare, "ota_commission") ?? Dec(fare, "commission"), OtaCommissionGst = Dec(fare, "ota_commission_gst") ?? Dec(fare, "gst_on_commission"),
                    OperatorOffer = Dec(fare, "operator_offer"), OtaTakeHome = Dec(fare, "ota_take_home"),
                });
                var pay = Str(b, "payment");
                db.Payments.Add(new Payment
                {
                    TenantId = tenant.Id, BookingId = booking.Id, Amount = booking.TotalFare, Method = Str(b, "payment_method") ?? booking.Channel,
                    Status = pay switch { "paid" => "PAID", "pending" => "PENDING", _ => booking.Channel is "redbus" or "abhibus" or "paytm" ? "RECEIVABLE" : "PENDING" },
                    Reference = "legacy", CreatedAt = booking.DateOfIssue,
                });
                foreach (var p in booking.Passengers.Where(_ => !cancelled))
                    db.SeatAllocations.Add(new SeatAllocation { TenantId = tenant.Id, TripId = tripId, CoachSeatId = p.CoachSeatId, SeatCode = p.SeatCode, FromSeq = booking.FromSeq, ToSeq = booking.ToSeq,
                        Kind = AllocationKind.Booked, Gender = p.Gender, BookingPassengerId = p.Id, CreatedAt = now });
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                bookingCount++; paxCount += booking.Passengers.Count;
            }
            catch (DbUpdateException ex)
            {
                // Legacy data contained an overlapping allocation; the new invariant refuses it. Logged for cutover review.
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                log.LogWarning("Skipped legacy PNR {Pnr}: {Error}", pnr, ex.InnerException?.Message);
                skipped++;
            }
        }
        await ImportBusinessAsync(root, tenant.Id);
        return new Report(cityCount, coachCount, routeCount, tripCount, bookingCount, paxCount, skipped);
    }

    /// <summary>Legacy role → modern role. Unknown roles become viewer (least privilege).</summary>
    public static string MapRole(string? legacy) => legacy switch
    {
        "owner" => "owner",
        "manager" => "admin",
        "accountant" => "accounts",
        "booking_executive" or "pickup_manager" => "ops",
        "agent" => "agent",
        _ => "viewer",
    };

    /// <summary>CRM, accounts, IAM and compliance collections. Each collection is imported once (skipped if the tenant already has rows).</summary>
    private async Task ImportBusinessAsync(JsonElement root, long tenantId)
    {
        IEnumerable<JsonElement> Col(string name) => root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];
        static DateTime Ts(string? s) => s is not null && DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : DateTime.UtcNow;
        long? L(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : null;

        var phones = await db.Customers.Select(c => c.Phone).ToHashSetAsync();
        // Route expense templates (legacy route.expenses.fixed/running, per_day ≙ per scheduled trip-day)
        var routesWithTemplate = await db.Set<RouteExpenseItem>().Select(x => x.RouteId).Distinct().ToHashSetAsync();
        var knownRoutes = await db.Routes.Select(r => r.Id).ToHashSetAsync();
        foreach (var r in Col("routes"))
        {
            if (L(r, "id") is not { } rid || !knownRoutes.Contains(rid) || routesWithTemplate.Contains(rid)) continue;
            if (!r.TryGetProperty("expenses", out var ex) || ex.ValueKind != JsonValueKind.Object) continue;
            var seen = new HashSet<(string, string)>();
            foreach (var type in new[] { "fixed", "running" })
                if (ex.TryGetProperty(type, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var it in arr.EnumerateArray())
                    {
                        var label = Str(it, "label") ?? Str(it, "key") ?? "";
                        var key = Reports.ReportsService.ExpenseKey(Str(it, "key") ?? label);
                        if (key.Length == 0 || Dec(it, "per_day") is not >= 0 || !seen.Add((type, key))) continue;
                        db.Set<RouteExpenseItem>().Add(new RouteExpenseItem { RouteId = rid, Type = type, Key = key, Label = label, PerTrip = Dec(it, "per_day")!.Value });
                    }
        }
        foreach (var c in Col("customers"))
        {
            var phone = Str(c, "phone");
            if (phone is null || !phones.Add(phone)) continue;
            db.Customers.Add(new Customer { TenantId = tenantId, Phone = phone, Name = Str(c, "name") ?? "", Email = Str(c, "email"), Tier = Str(c, "tier") ?? "Bronze", Miles = Int(c, "miles") ?? 0, CreatedAt = Ts(Str(c, "created_at")) });
        }
        var userPhones = await db.Users.Select(u => u.Phone).ToHashSetAsync();
        foreach (var u in Col("users"))
        {
            var phone = Str(u, "phone");
            if (phone is null || !userPhones.Add(phone)) continue;
            db.Users.Add(new AppUser
            {
                TenantId = tenantId, Phone = phone, Name = Str(u, "name") ?? "", Email = Str(u, "email"), LegacyRole = Str(u, "role"), Role = MapRole(Str(u, "role")),
                Status = Str(u, "status") == "INACTIVE" ? "INACTIVE" : "ACTIVE", CommissionPct = Dec(u, "commission_pct"), CreditLimit = Dec(u, "credit_limit"),
                CreatedAt = Ts(Str(u, "created_at")), // no password: legacy used OTP; an admin must set one (see RUNBOOK)
            });
        }
        var branchIds = await db.Branches.Select(b => b.Id).ToHashSetAsync();
        foreach (var b in Col("branches"))
            if (L(b, "id") is { } id && branchIds.Add(id))
                db.Branches.Add(new Branch { Id = id, TenantId = tenantId, Name = Str(b, "name") ?? "", CityId = L(b, "city_id"), Address = Str(b, "address"), Phone = Str(b, "phone") });

        if (!await db.ChatMessages.AnyAsync())
            foreach (var m in Col("messages"))
                db.ChatMessages.Add(new ChatMessage
                {
                    TenantId = tenantId, ConversationId = Str(m, "conversation_id") ?? "", Direction = Str(m, "direction") == "out" ? "out" : "in", Channel = Str(m, "channel") ?? "whatsapp",
                    Text = Str(m, "text") ?? "", Phone = Str(m, "phone") ?? "", Ts = Ts(Str(m, "ts")), Read = m.TryGetProperty("read", out var r) && r.ValueKind == JsonValueKind.True,
                    By = Str(m, "by"), DeliveryStatus = Str(m, "direction") == "out" ? "recorded" : "received",
                });
        if (!await db.ChatBlocks.AnyAsync())
            foreach (var bl in Col("chat_blocks").GroupBy(x => Str(x, "phone")).Where(g => g.Key is not null).Select(g => g.First()))
                db.ChatBlocks.Add(new ChatBlock { TenantId = tenantId, Phone = Str(bl, "phone")!, Reason = Str(bl, "reason") ?? "spam", By = Str(bl, "by") ?? "legacy", At = Ts(Str(bl, "at")) });
        if (!await db.CallLogs.AnyAsync())
            foreach (var c in Col("calls"))
                db.CallLogs.Add(new CallLog
                {
                    TenantId = tenantId, Direction = Str(c, "direction") == "incoming" ? "incoming" : "outgoing", Kind = Str(c, "kind") ?? "manual", Phone = Str(c, "phone") ?? "",
                    PassengerName = Str(c, "passenger_name"), Pnr = Str(c, "pnr"), TripId = L(c, "schedule_id"), Status = Str(c, "status") ?? "logged", DurationS = Int(c, "duration_s") ?? 0,
                    Notes = Str(c, "notes"), Agent = Str(c, "agent") ?? "", Ts = Ts(Str(c, "ts")),
                });
        if (!await db.OtaRatings.AnyAsync())
            foreach (var x in Col("ota_ratings"))
            {
                var fu = x.TryGetProperty("follow_up", out var f) && f.ValueKind == JsonValueKind.Object ? f : default;
                db.OtaRatings.Add(new OtaRating
                {
                    TenantId = tenantId, Ota = Str(x, "ota") ?? "", Pnr = Str(x, "pnr"), PassengerName = Str(x, "passenger_name"), Phone = Str(x, "phone"), TripId = L(x, "schedule_id"),
                    TravelAt = Date(x, "travel_at"), Rating = Int(x, "rating") ?? 0, RatedAt = Date(x, "rated_at") ?? DateOnly.FromDateTime(DateTime.UtcNow), Review = Str(x, "review"),
                    OperatorReply = Str(x, "operator_reply"), RepliedBy = Str(x, "replied_by"),
                    FollowUpStatus = fu.ValueKind == JsonValueKind.Object ? Str(fu, "status") : null, FollowUpNote = fu.ValueKind == JsonValueKind.Object ? Str(fu, "note") : null,
                });
            }
        if (!await db.LedgerEntries.AnyAsync())
            foreach (var e in Col("ledger"))
            {
                var key = Str(e, "channel_key"); var amt = Dec(e, "amount");
                if (key is null || amt is not > 0) continue;
                db.LedgerEntries.Add(new LedgerEntry
                {
                    TenantId = tenantId, ChannelKey = key, ChannelType = Str(e, "channel_type") ?? key.Split(':')[0], Type = Str(e, "type") == "debit" ? "debit" : "credit",
                    Amount = amt.Value, Note = Str(e, "note") ?? "", Date = Date(e, "date") ?? DateOnly.FromDateTime(DateTime.UtcNow), By = Str(e, "by") ?? "legacy", CreatedAt = Ts(Str(e, "created_at")),
                });
            }
        if (!await db.ComplianceDocuments.AnyAsync())
            foreach (var d in Col("documents"))
                if (L(d, "owner_id") is { } oid)
                    db.ComplianceDocuments.Add(new ComplianceDocument
                    {
                        TenantId = tenantId, OwnerType = Str(d, "owner_type") ?? "vehicle", OwnerId = oid, DocumentType = Str(d, "document_type") ?? "",
                        DocumentName = Str(d, "document_name") ?? "", ExpiryDate = Date(d, "expiry_date"), Category = Str(d, "category"), VerificationStatus = Str(d, "verification_status"),
                    });
        if (!await db.TripExpenses.AnyAsync())
            foreach (var x in Col("trip_expenses"))
                if (L(x, "schedule_id") is { } sid && Dec(x, "amount") is >= 0 and var amt)
                    db.TripExpenses.Add(new TripExpense { TenantId = tenantId, TripId = sid, Category = Str(x, "label") ?? Str(x, "key") ?? "other", Amount = amt, Note = Str(x, "source"), By = "legacy", At = Ts(Str(x, "created_at")) });
        // Legacy booking.cancellations[] (charge kept / refund / seats / when) → cancellations. Backfilled per booking that has none yet,
        // so re-running the import over an existing database repairs earlier imports without duplicating rows.
        {
            var byPnr = await db.Bookings.AsNoTracking().Select(b => new { b.Id, b.Pnr }).ToDictionaryAsync(b => b.Pnr, b => b.Id);
            var hasCxl = (await db.Cancellations.AsNoTracking().Select(c => c.BookingId).Distinct().ToListAsync()).ToHashSet();
            foreach (var b in Col("bookings"))
            {
                // booked_by.name was added to the booking import later: fill it on rows imported before (only where still null)
                if (Str(b, "pnr") is { } bp && byPnr.TryGetValue(bp, out var bbid) && b.TryGetProperty("booked_by", out var bb) && bb.ValueKind == JsonValueKind.Object && Str(bb, "name") is { } bname)
                    await db.Bookings.Where(x => x.Id == bbid && x.BookedBy == null).ExecuteUpdateAsync(u => u.SetProperty(x => x.BookedBy, bname));
                if (Str(b, "pnr") is { } ap && byPnr.TryGetValue(ap, out var abid) && Str(b, "agent_phone") is { Length: > 0 } aphone)
                    await db.Bookings.Where(x => x.Id == abid && x.AgentPhone == null).ExecuteUpdateAsync(u => u.SetProperty(x => x.AgentPhone, aphone));
                if (Str(b, "pnr") is not { } pnr || !byPnr.TryGetValue(pnr, out var bid) || hasCxl.Contains(bid)) continue;
                if (!b.TryGetProperty("cancellations", out var cs) || cs.ValueKind != JsonValueKind.Array) continue;
                DateTime? lastAt = null;
                foreach (var c in cs.EnumerateArray())
                {
                    var at = Ts(Str(c, "at"));
                    lastAt = at;
                    db.Cancellations.Add(new Cancellation
                    {
                        TenantId = tenantId, BookingId = bid, CreatedAt = at, Charge = Dec(c, "charge") ?? 0, Refund = Dec(c, "refund") ?? 0,
                        Seats = c.TryGetProperty("seats", out var ss) && ss.ValueKind == JsonValueKind.Array ? ss.EnumerateArray().Select(x => x.ToString()).ToArray() : [],
                        Reason = Str(c, "by") is "operator" or "bus_cancellation" ? "bus_cancellation" : "customer",
                        Notes = string.Join(" · ", new[] { Str(c, "reason"), Str(c, "actor") is { } who ? $"by {who}" : null, "legacy" }.Where(x => !string.IsNullOrEmpty(x))),
                    });
                }
                if (lastAt is { } when) await db.Bookings.Where(x => x.Id == bid && x.DateOfCancellation == null).ExecuteUpdateAsync(u => u.SetProperty(x => x.DateOfCancellation, when));
            }
            await db.SaveChangesAsync();
            await RepairLegacyPassengerGstAsync(db);
            db.ChangeTracker.Clear(); // the GST repair is set-based SQL: drop entities tracked with pre-repair fares
            await RepairLegacyCancellationMoneyAsync(db);
        }
        if (!await db.SarathiConversations.AnyAsync())
            foreach (var s in Col("sarathi"))
                db.SarathiConversations.Add(new SarathiConversation
                {
                    TenantId = tenantId, Owner = $"legacy-user:{L(s, "user_id")}", Title = Str(s, "title") ?? "",
                    MessagesJson = s.TryGetProperty("messages", out var ms) ? ms.GetRawText() : "[]", CreatedAt = Ts(Str(s, "created_at")), UpdatedAt = Ts(Str(s, "created_at")),
                });
        // Staff payroll (legacy fleet → attendance / advances / reimbursements / payouts). Rows of unknown staff are skipped.
        var staffIds = await db.Staff.Select(s => s.Id).ToHashSetAsync();
        var tripIds = await db.Trips.Select(t => t.Id).ToHashSetAsync();
        if (!await db.StaffAttendance.AnyAsync())
            foreach (var a in Col("attendance").OrderBy(x => L(x, "id")))
                if (L(a, "staff_id") is { } sid && staffIds.Contains(sid) && Date(a, "date") is { } d)
                    db.StaffAttendance.Add(new StaffAttendance
                    {
                        TenantId = tenantId, StaffId = sid, Date = d, Status = Str(a, "status") ?? "present",
                        TripId = L(a, "schedule_id") is { } t && tripIds.Contains(t) ? t : null,
                        Source = Str(a, "source") ?? "manual", State = Str(a, "state") == "approved" ? "approved" : "draft", Amount = Dec(a, "amount") ?? 0,
                    });
        if (!await db.StaffAdvances.AnyAsync())
            foreach (var a in Col("advances").OrderBy(x => L(x, "id")))
                if (L(a, "staff_id") is { } sid && staffIds.Contains(sid) && Dec(a, "amount") is > 0 and var amt)
                    db.StaffAdvances.Add(new StaffAdvance
                    {
                        TenantId = tenantId, StaffId = sid, AdvanceType = Str(a, "advance_type") ?? "salary", Amount = amt,
                        DateIssued = Date(a, "date_issued") ?? DateOnly.FromDateTime(DateTime.UtcNow), Reason = Str(a, "reason"),
                        PaymentMode = Str(a, "payment_mode") ?? "cash", RecoveryMethod = Str(a, "recovery_method") ?? "one_time",
                        NumInstallments = Int(a, "num_installments"), InterestRate = Dec(a, "interest_rate"),
                        AmountRecovered = Math.Min(amt, Dec(a, "amount_recovered") ?? 0), Status = Str(a, "status") ?? "disbursed",
                    });
        if (!await db.StaffReimbursements.AnyAsync())
            foreach (var x in Col("reimbursements").OrderBy(x => L(x, "id")))
                if (L(x, "staff_id") is { } sid && staffIds.Contains(sid))
                    db.StaffReimbursements.Add(new StaffReimbursement
                    {
                        TenantId = tenantId, StaffId = sid, Category = Str(x, "category") ?? "Other", Amount = Dec(x, "amount") ?? 0,
                        Date = Date(x, "date") ?? DateOnly.FromDateTime(DateTime.UtcNow), Description = Str(x, "description") ?? "",
                        Receipt = Str(x, "receipt"), Status = Str(x, "status") ?? "pending", By = Str(x, "by"),
                    });
        if (!await db.StaffPayouts.AnyAsync())
            foreach (var p in Col("payouts").OrderBy(x => L(x, "id")))
                if (L(p, "staff_id") is { } sid && staffIds.Contains(sid) && Date(p, "period_start") is { } ps && Date(p, "period_end") is { } pe)
                    db.StaffPayouts.Add(new StaffPayout
                    {
                        TenantId = tenantId, PayoutNo = Str(p, "payout_no") ?? $"PAY-LEGACY-{L(p, "id")}", StaffId = sid, PeriodStart = ps, PeriodEnd = pe,
                        Days = Int(p, "days") ?? 0, Gross = Dec(p, "gross") ?? 0, Deductions = Dec(p, "deductions") ?? 0,
                        AdvancesRecovered = Dec(p, "advances_recovered") ?? 0, Reimbursements = Dec(p, "reimbursements"), Net = Dec(p, "net") ?? 0,
                        Status = Str(p, "status") ?? "draft", ApprovedBy = Str(p, "approved_by"), PaidAt = Date(p, "paid_at"),
                        PaymentMode = Str(p, "payment_mode"), Reference = Str(p, "reference"),
                    });
        await db.SaveChangesAsync();
        await ImportAccountsSuiteAsync(root, tenantId);
        await ImportSettingsAsync(root);
    }

    /// <summary>
    /// Settings suite: legacy <c>_meta</c> keys and settings collections become tenant documents (only when absent, so
    /// edits made in the new app are never overwritten); users get branch / login count / Team &amp; access profile and
    /// branches their code and extra fields (backfilled only where still empty).
    /// </summary>
    private async Task ImportSettingsAsync(JsonElement root)
    {
        var existing = await db.TenantDocuments.Select(d => d.Key).ToHashSetAsync();
        void Put(string key, JsonElement v)
        {
            if (!existing.Add(key)) return;
            db.TenantDocuments.Add(new TenantDocument { TenantId = db.CurrentTenantId, Key = key, Json = v.GetRawText(), UpdatedAt = DateTime.UtcNow });
        }
        if (root.TryGetProperty("_meta", out var meta) && meta.ValueKind == JsonValueKind.Object)
            foreach (var p in meta.EnumerateObject())
                if (p.Name is not ("reconciliation_config")) Put(p.Name, p.Value);
        foreach (var col in new[] { "speed_dials", "notification_subscriptions", "notification_delivery_log", "iam_groups", "iam_access_rules_v28" })
            if (root.TryGetProperty(col, out var a) && a.ValueKind == JsonValueKind.Array) Put(col, a);
        // Legacy collections list in insertion order (db.col().all()); keep the city order for pickers.
        if (root.TryGetProperty("cities", out var ca) && ca.ValueKind == JsonValueKind.Array && existing.Add("city_order"))
            db.TenantDocuments.Add(new TenantDocument { TenantId = db.CurrentTenantId, Key = "city_order", UpdatedAt = DateTime.UtcNow,
                Json = JsonSerializer.Serialize(ca.EnumerateArray().Select(c => c.GetProperty("id").GetInt64())) });

        static long? Lng(JsonElement e, string p) => e.TryGetProperty(p, out var v) ? v.ValueKind switch
        {
            JsonValueKind.Number => v.GetInt64(), JsonValueKind.String when long.TryParse(v.GetString(), out var x) => x, _ => null,
        } : null;
        static string[] Strs(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : [];
        var users = await db.Users.ToDictionaryAsync(u => u.Phone);
        if (root.TryGetProperty("users", out var ua) && ua.ValueKind == JsonValueKind.Array)
            foreach (var u in ua.EnumerateArray())
            {
                if (Str(u, "phone") is not { } phone || !users.TryGetValue(phone, out var row)) continue;
                row.BranchId ??= Lng(u, "branch_id");
                if (row.LoginCount == 0) row.LoginCount = (int)(Lng(u, "login_count") ?? 0);
                if (row.LastLoginAt is null && Str(u, "last_login_at") is { } ll && DateTime.TryParse(ll, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out var lld)) row.LastLoginAt = lld;
                if (row.DeletedAt is null && Str(u, "deleted_at") is { } da && DateTime.TryParse(da, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out var dd)) row.DeletedAt = dd;
                if (row.ProfileJson is null)
                    row.ProfileJson = Settings.LegacyIam.ProfileJson(new Settings.LegacyIam.Profile
                    {
                        Language = Str(u, "language") ?? "English", Mode = Str(u, "mode") ?? "Online", AgentCategory = Str(u, "agent_category") ?? "agent",
                        AgentType = Str(u, "agent_type") ?? "postpaid", MasterAgentId = Lng(u, "master_agent_id"),
                        LimitRoutes = u.TryGetProperty("limit_routes", out var lr) && lr.ValueKind == JsonValueKind.True,
                        RouteIds = u.TryGetProperty("route_ids", out var ri) && ri.ValueKind == JsonValueKind.Array ? ri.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetInt64() : long.TryParse(x.GetString(), out var n) ? n : 0).Where(x => x > 0).ToArray() : [],
                        ExtraPermissions = Strs(u, "extra_permissions"), DeniedPermissions = Strs(u, "denied_permissions"), CorridorTags = Strs(u, "corridor_tags"),
                    });
            }
        var branches = await db.Branches.ToDictionaryAsync(b => b.Id);
        if (root.TryGetProperty("branches", out var ba) && ba.ValueKind == JsonValueKind.Array)
            foreach (var b in ba.EnumerateArray())
            {
                if (Lng(b, "id") is not { } id || !branches.TryGetValue(id, out var row)) continue;
                row.Code ??= Str(b, "code");
                if (row.ExtraJson is null)
                {
                    var extra = new System.Text.Json.Nodes.JsonObject();
                    foreach (var p in b.EnumerateObject())
                        if (p.Name is not ("id" or "name" or "city_id" or "address" or "phone" or "code")) extra[p.Name] = System.Text.Json.Nodes.JsonNode.Parse(p.Value.GetRawText());
                    if (extra.Count > 0) row.ExtraJson = extra.ToJsonString();
                }
            }
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Daily Ops trip readings (km / fuel / telemetry / stop stamps / trip status), loyalty coupons, operator statements,
    /// OTA settlement terms and agent terms. Trip readings are backfilled only where still null; collections are imported once.
    /// </summary>
    private async Task ImportAccountsSuiteAsync(JsonElement root, long tenantId)
    {
        IEnumerable<JsonElement> Col(string name) => root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];
        static DateTime Ts(string? s) => s is not null && DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : DateTime.UtcNow;
        static string? Obj(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Object && v.EnumerateObject().Any() ? v.GetRawText() : null;

        var trips = await db.Trips.Where(t => t.TripStatus == null && t.Km == null && t.TelemetryJson == null).ToDictionaryAsync(t => t.Id);
        foreach (var s in Col("schedules"))
        {
            if (!s.TryGetProperty("id", out var idEl) || !trips.TryGetValue(idEl.GetInt64(), out var t)) continue;
            t.DepartureTime = TimeOnly.TryParse(Str(s, "departure_time"), out var dep) ? dep : null;
            t.TripStatus = Str(s, "trip_status");
            t.Km = Dec(s, "km");
            t.FuelL = Dec(s, "fuel_l");
            t.DelayMinutes = Int(s, "delay_minutes");
            t.TelemetryJson = Obj(s, "telemetry");
            t.StopEventsJson = Obj(s, "stop_events");
        }

        if (!await db.Coupons.AnyAsync())
            foreach (var c in Col("coupons"))
            {
                var code = Str(c, "code")?.Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(code) || Dec(c, "discount_value") is not > 0) continue;
                db.Coupons.Add(new Coupon
                {
                    TenantId = tenantId, Code = code, Description = Str(c, "description") ?? "", DiscountType = Str(c, "discount_type") is "percent" or "percentage" ? "percent" : "flat",
                    DiscountValue = Dec(c, "discount_value")!.Value, MinFare = Dec(c, "min_fare"), MaxDiscountAmount = Dec(c, "max_discount_amount"),
                    TotalLimit = Int(c, "total_limit"), PerUserLimit = Int(c, "per_user_limit"), ValidFrom = Date(c, "valid_from"), ValidUntil = Date(c, "valid_until"),
                    Audience = Str(c, "audience") ?? "all", Channels = c.TryGetProperty("channels", out var ch) && ch.ValueKind == JsonValueKind.Array ? ch.EnumerateArray().Select(x => x.ToString()).ToArray() : [],
                    Stackable = c.TryGetProperty("stackable", out var st) && st.ValueKind == JsonValueKind.True, Private = c.TryGetProperty("private", out var pr) && pr.ValueKind == JsonValueKind.True,
                    IsActive = !(c.TryGetProperty("is_active", out var ia) && ia.ValueKind == JsonValueKind.False), CreatedAt = Ts(Str(c, "created_at")),
                });
            }
        if (!await db.CouponRedemptions.AnyAsync())
            foreach (var r in Col("coupon_redemptions"))
                if (Str(r, "code") is { } code)
                    db.CouponRedemptions.Add(new CouponRedemption { TenantId = tenantId, Code = code.ToUpperInvariant(), Pnr = Str(r, "pnr"), Phone = Str(r, "phone"), Amount = Dec(r, "amount") ?? 0, At = Ts(Str(r, "at")) });
        if (!await db.OperatorDocuments.AnyAsync())
            foreach (var d in Col("invoices"))
                if (Date(d, "date") is { } date)
                    db.OperatorDocuments.Add(new OperatorDocument
                    {
                        TenantId = tenantId, Kind = Str(d, "kind") ?? "invoice", Label = Str(d, "label") ?? "", Name = Str(d, "name") ?? "", Month = Str(d, "month"),
                        Date = date, Amount = Dec(d, "amount"), Status = Str(d, "status"), CreatedAt = Ts(Str(d, "created_at")),
                    });
        if (!await db.OperatorPayments.AnyAsync())
            foreach (var p in Col("invoice_payments"))
                if (Dec(p, "amount") is > 0 and var amt)
                    db.OperatorPayments.Add(new OperatorPayment { TenantId = tenantId, Amount = amt, Reference = Str(p, "reference") ?? "", By = Str(p, "by") ?? "legacy", At = Ts(Str(p, "at") ?? Str(p, "created_at")) });
        if (!await db.OtaSettlementConfigs.AnyAsync()
            && root.GetProperty("_meta").TryGetProperty("reconciliation_config", out var cfg) && cfg.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var c in cfg.EnumerateArray())
                if (Str(c, "ota_slug") is { Length: > 0 } slug)
                    db.OtaSettlementConfigs.Add(new OtaSettlementConfig
                    {
                        TenantId = tenantId, OtaSlug = slug, DisplayName = Str(c, "ota_display_name") ?? slug, CommissionPercent = Dec(c, "commission_percent") ?? 0,
                        CommissionBase = Str(c, "commission_base") == "fare_plus_gst" ? "fare_plus_gst" : "fare_only", TdsPercent = Dec(c, "tds_percent") ?? 0,
                        GstOnCommissionPercent = Dec(c, "gst_on_commission_percent") ?? 18, TaxOnFarePercent = Dec(c, "tax_on_fare_percent") ?? 0,
                        SettlementMode = Str(c, "settlement_mode") ?? "DOJ", SettlementCycleDays = Int(c, "settlement_cycle_days") ?? 7, TdsSection = Str(c, "tds_section"),
                        MatchTolerance = Dec(c, "match_tolerance"), TaxReceivableFromOta = c.TryGetProperty("tax_receivable_from_ota", out var tr) && tr.ValueKind == JsonValueKind.True,
                        CommissionKeptOnPassengerCancel = c.TryGetProperty("commission_kept_on_passenger_cancel", out var ck) && ck.ValueKind == JsonValueKind.True,
                        IsActive = !(c.TryGetProperty("is_active", out var ia) && ia.ValueKind == JsonValueKind.False), SortOrder = i++,
                    });
        }
        var agents = await db.Users.Where(u => u.Role == "agent" && u.AgentTermsJson == null).ToDictionaryAsync(u => u.Phone);
        foreach (var u in Col("users"))
            if (Str(u, "phone") is { } phone && agents.TryGetValue(phone, out var a))
            {
                a.CreditLimit ??= Dec(u, "credit_limit");
                a.AgentTermsJson = Obj(u, "agent_terms");
            }
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Audit A-06: legacy passengers were imported with Fare = BaseFare = pre-GST seat fare and Gst = 0, while the booking total is
    /// GST-inclusive (every imported booking: total = Σfare × 1.05). Native semantics are Fare = BaseFare + Gst, and cancellations split
    /// Fare, so a cancellation of an imported ticket under-refunded the GST and GST reports were wrong. Idempotent repair (tenant-scoped):
    /// for bookings whose passengers all have Gst = 0 and Fare = BaseFare and whose total exceeds Σbase, the difference is spread as GST
    /// in proportion to base fare (last passenger absorbs rounding) so Σfare == total.
    /// </summary>
    internal static Task<int> RepairLegacyPassengerGstAsync(GdsDbContext db) => db.Database.ExecuteSqlInterpolatedAsync($@"
WITH cand AS (
  SELECT b.id AS bid, b.total_fare - SUM(p.base_fare) AS gt, SUM(p.base_fare) AS base
  FROM bookings b JOIN booking_passengers p ON p.booking_id = b.id
  WHERE b.tenant_id = {db.CurrentTenantId}
  GROUP BY b.id, b.total_fare
  HAVING bool_and(p.gst = 0 AND p.fare = p.base_fare) AND SUM(p.base_fare) > 0 AND b.total_fare > SUM(p.base_fare)),
r AS (
  SELECT p.id, c.gt, ROUND(c.gt * p.base_fare / c.base, 2) AS g,
         ROW_NUMBER() OVER (PARTITION BY p.booking_id ORDER BY p.id DESC) AS rn,
         SUM(ROUND(c.gt * p.base_fare / c.base, 2)) OVER (PARTITION BY p.booking_id) AS sg
  FROM booking_passengers p JOIN cand c ON c.bid = p.booking_id),
f AS (SELECT id, CASE WHEN rn = 1 THEN g + (gt - sg) ELSE g END AS gst FROM r)
UPDATE booking_passengers p SET gst = f.gst, fare = p.base_fare + f.gst FROM f WHERE f.id = p.id");

    /// <summary>Upgrade step for already-imported tenants (CLI <c>repair-legacy-money</c>): GST repair then cancellation-money repair, atomically, audited.</summary>
    public static async Task<(int Gst, int Cancellation)> RepairLegacyMoneyAsync(GdsDbContext db, string actor)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var gst = await RepairLegacyPassengerGstAsync(db);
        db.ChangeTracker.Clear();
        var cx = await RepairLegacyCancellationMoneyAsync(db);
        db.AuditLogs.Add(new AuditLog { TenantId = db.CurrentTenantId, Actor = actor, Action = "LEGACY_MONEY_REPAIR", Entity = "tenant", EntityId = db.CurrentTenantId.ToString(),
            DataJson = JsonSerializer.Serialize(new { gstPassengerRows = gst, cancellationRows = cx, audit = "A-05/A-06" }), At = DateTime.UtcNow });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return (gst, cx);
    }

    /// <summary>
    /// Audit A-05: legacy cancellations were imported without their refund obligation and without per-seat charge/refund, so imported
    /// refunds were invisible to refund settlement and passenger rows did not reconcile. Idempotent repair: adds the missing refund row
    /// per cancellation and spreads each cancellation's legacy charge/refund over the cancelled seats it names, in proportion to fare
    /// (last seat absorbs rounding). Seats that already carry money are left alone; legacy amounts are the source of truth.
    /// </summary>
    internal static async Task<int> RepairLegacyCancellationMoneyAsync(GdsDbContext db)
    {
        var fixedRows = 0;
        var withRefund = (await db.Refunds.Select(r => r.CancellationId).ToListAsync()).ToHashSet();
        var cxl = await db.Cancellations.ToListAsync();
        foreach (var c in cxl.Where(c => !withRefund.Contains(c.Id)))
        {
            db.Refunds.Add(new Refund { TenantId = c.TenantId, CancellationId = c.Id, Amount = c.Refund, CreatedAt = c.CreatedAt });
            fixedRows++;
        }
        var bookingIds = cxl.Select(c => c.BookingId).Distinct().ToList();
        var pax = (await db.BookingPassengers.Where(p => bookingIds.Contains(p.BookingId) && p.Status == "CANCELLED").ToListAsync())
            .GroupBy(p => p.BookingId).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var c in cxl)
        {
            var seats = (pax.GetValueOrDefault(c.BookingId) ?? [])
                .Where(p => p.CancellationCharge == 0 && p.RefundAmount == 0 && c.Seats.Contains(p.SeatCode, StringComparer.OrdinalIgnoreCase)).OrderBy(p => p.Id).ToList();
            if (seats.Count == 0) continue;
            var fares = seats.Sum(p => p.Fare);
            if (c.Charge + c.Refund > fares + 0.01m) continue; // inconsistent source row: keep cancellation-level amounts only (reported by A-05)
            decimal chargeLeft = c.Charge, refundLeft = c.Refund;
            for (var i = 0; i < seats.Count; i++)
            {
                var last = i == seats.Count - 1;
                var w = fares > 0 ? seats[i].Fare / fares : 1m / seats.Count;
                var ch = last ? chargeLeft : Math.Round(c.Charge * w, 2, MidpointRounding.AwayFromZero);
                var rf = last ? refundLeft : Math.Round(c.Refund * w, 2, MidpointRounding.AwayFromZero);
                seats[i].CancellationCharge = ch; seats[i].RefundAmount = rf; seats[i].CancelledAt ??= c.CreatedAt;
                chargeLeft -= ch; refundLeft -= rf; fixedRows++;
            }
        }
        await db.SaveChangesAsync();
        return fixedRows;
    }

    private static string? Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : null;

    private static void ApplyCoach(CoachTemplate t, JsonElement c)
    {
        t.Status = Str(c, "status") ?? "active";
        t.AmenitiesJson = c.TryGetProperty("amenities", out var a) && a.ValueKind == JsonValueKind.Array ? a.GetRawText() : "[]";
    }

    private static void ApplyVehicle(Vehicle x, JsonElement v)
    {
        x.VehicleRole = Str(v, "vehicle_role");
        x.OdometerReading = Int(v, "odometer_reading");
        x.PositionJson = v.TryGetProperty("position", out var p) && p.ValueKind == JsonValueKind.Object ? p.GetRawText() : null;
        x.HealthJson = v.TryGetProperty("health", out var h) && h.ValueKind == JsonValueKind.Object ? h.GetRawText() : null;
    }

    private static void ApplyMetro(RouteStage stage, JsonElement s)
    {
        stage.PickupType = Str(s, "pickup_type");
        stage.ExchangePoint = Str(s, "exchange_point");
        stage.ExchangeTime = TimeOnly.TryParse(Str(s, "exchange_time"), out var t) ? t : null;
        stage.MetroDescription = Str(s, "metro_description");
    }

    private static void ApplyHeader(Route route, JsonElement r)
    {
        route.AltName = Str(r, "alt_name");
        route.ArrivalTime = TimeOnly.TryParse(Str(r, "arrival_time"), out var at) ? at : null;
        route.ArrivalDay = Int(r, "arrival_day");
        route.DurationMinutes = Int(r, "duration_minutes");
        route.DistanceKm = Dec(r, "distance_km");
        route.SettingsJson ??= JourneyOS.Api.Operations.RouteSettings.FromLegacy(r);   // backfill only: never overwrite operator edits
        route.StartDate = DateOnly.TryParse(Str(r, "start_date")?[..Math.Min(10, Str(r, "start_date")!.Length)], out var sd) ? sd : null;
        route.EndDate = DateOnly.TryParse(Str(r, "end_date")?[..Math.Min(10, Str(r, "end_date")!.Length)], out var ed) ? ed : null;
    }
    private static DateOnly? Date(JsonElement e, string p) => Str(e, p) is { Length: >= 10 } s && DateOnly.TryParse(s[..10], out var d) ? d : null;
    private static int? Int(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
    private static decimal? Dec(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;
}
