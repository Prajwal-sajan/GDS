using JourneyOS.Api.Admin;
using JourneyOS.Api.Persistence;

namespace JourneyOS.Api.Inventory;

/// <summary>
/// The effective timetable of one departure: the route template with the trip's own corrections applied.
/// Per-trip stop edits and timing changes (legacy ops.js /trips/:sid/delay shifts every not-yet-reached stop into
/// schedule.stage_overrides) live in <see cref="Trip.StageOverridesJson"/>; city-level times move by <see cref="Trip.DelayMinutes"/>.
/// Everything published to an OTA and every cutoff check must read times through here, never from the bare route.
/// </summary>
public sealed class TripTimetable(Trip trip)
{
    private readonly Dictionary<long, ScheduleEndpoints.StageOverride> overrides = ScheduleEndpoints.StageOverrides(trip);

    public Trip Trip => trip;

    /// <summary>Route stage with this trip's overrides applied (detached copy when overridden).</summary>
    public RouteStage Stage(RouteStage s) => ScheduleEndpoints.Overlay(s, overrides);

    /// <summary>Local wall-clock time of a boarding/dropping point on this departure.</summary>
    public DateTime StageLocal(RouteStage s)
    {
        var e = Stage(s);
        return TripClock.Local(trip.TravelDate, e.Day, e.Time);
    }

    /// <summary>Local wall-clock time of a route city stop on this departure (template time + timing change).</summary>
    public DateTime StopLocal(RouteStop s) => TripClock.Local(trip.TravelDate, s.Day, s.Time).AddMinutes(trip.DelayMinutes ?? 0);

    /// <summary>Minutes from 00:00 of the travel date (RedBus ticket pickupTime / dropTime / primeDepartureTime).</summary>
    public int Minutes(DateTime local) => (int)(local - trip.TravelDate.ToDateTime(TimeOnly.MinValue)).TotalMinutes;

    public DateTime StageUtc(RouteStage s, string timeZone) => TripClock.ToUtc(StageLocal(s), timeZone);
}
