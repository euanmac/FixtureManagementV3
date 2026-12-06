using FixtureManagement.Shared.Dtos;

namespace FixtureManagement.Shared.Allocation;

public enum AllocationSource
{
    /// <summary>Allocated by hand (or an earlier run) and confirmed.</summary>
    Confirmed,
    /// <summary>Allocated by hand (or an earlier run), not confirmed yet.</summary>
    Unconfirmed,
    /// <summary>Suggested by this run of the allocator – not saved yet.</summary>
    Suggested,
    Booking,
}

/// <summary>Something on a pitch: a fixture (FixtureId set) or a booking.</summary>
public record PitchEntry(TimeOnly Start, TimeOnly End, AllocationSource Source, string Title, Guid? FixtureId = null);

public record PitchTimeline(Guid PitchId, string PitchName, IReadOnlyList<PitchEntry> Entries);

public record FixtureNotAllocated(FixtureDto Fixture, string Reason);

/// <summary>One day: each pitch's timeline, then the fixtures still without a pitch.</summary>
public record AllocationDaySummary(
    DateOnly Date,
    IReadOnlyList<PitchTimeline> Pitches,
    IReadOnlyList<FixtureNotAllocated> NotAllocated,
    IReadOnlyList<FixtureDto> Skipped);

/// <summary>
/// What the pitches would look like if the allocator's suggestions were saved: existing allocations (confirmed or
/// not), the suggestions and bookings, per day and pitch, in time order – plus what couldn't be placed and what was
/// skipped (auto-allocate off). Pure, like <see cref="PitchAllocator"/>.
/// </summary>
public static class AllocationSummary
{
    /// <param name="input">What the allocator was given.</param>
    /// <param name="result">What it suggested. Pass <see cref="AllocationResult.Empty"/> for existing allocations only.</param>
    public static IReadOnlyList<AllocationDaySummary> Build(AllocationInput input, AllocationResult result)
    {
        var suggested = result.Allocated.ToDictionary(a => a.FixtureId);
        var notAllocated = result.NotAllocated.ToDictionary(n => n.FixtureId, n => n.Reason);
        var skipped = result.Skipped.ToHashSet();
        var pitchNames = input.Settings.Pitches.ToDictionary(p => p.PitchId, p => p.Name);
        var pitchOrder = input.Settings.Pitches.Select((p, i) => (p.PitchId, i)).ToDictionary(p => p.PitchId, p => p.i);

        return input.Fixtures
            .GroupBy(f => f.Date)
            .OrderBy(day => day.Key)
            .Select(day => new AllocationDaySummary(
                day.Key,
                Timelines(day.Key, day.ToList(), suggested, input.Bookings, pitchNames, pitchOrder),
                [.. day.Where(f => notAllocated.ContainsKey(f.Id)).OrderBy(f => f.Team.AgeGroup).ThenBy(f => f.Team.DisplayName)
                    .Select(f => new FixtureNotAllocated(f, notAllocated[f.Id]))],
                [.. day.Where(f => skipped.Contains(f.Id)).OrderBy(f => f.Team.AgeGroup).ThenBy(f => f.Team.DisplayName)]))
            .ToList();
    }

    private static IReadOnlyList<PitchTimeline> Timelines(DateOnly date, IReadOnlyList<FixtureDto> fixtures,
        IReadOnlyDictionary<Guid, ProposedAllocation> suggested, IEnumerable<BookingDto> bookings,
        IReadOnlyDictionary<Guid, string> pitchNames, IReadOnlyDictionary<Guid, int> pitchOrder)
    {
        var existing = fixtures
            .Where(f => f.Allocation is not null && f.Allocation.PitchId != Guid.Empty)
            .Select(f => (f.Allocation!.PitchId, f.Allocation.PitchName, Entry: new PitchEntry(
                f.Allocation.Start, f.Allocation.End,
                f.Allocation.IsConfirmed ? AllocationSource.Confirmed : AllocationSource.Unconfirmed,
                FixtureTitle(f), f.Id)));
        var proposed = fixtures
            .Where(f => suggested.ContainsKey(f.Id))
            .Select(f => (Fixture: f, Allocation: suggested[f.Id]))
            .Select(s => (s.Allocation.PitchId, s.Allocation.PitchName, Entry: new PitchEntry(
                s.Allocation.Start, s.Allocation.Start.Add(s.Allocation.Duration), AllocationSource.Suggested,
                FixtureTitle(s.Fixture), s.Fixture.Id)));
        var booked = bookings
            .Select(b => (Booking: b, Times: PitchAllocator.BookingOn(date, b)))
            .Where(b => b.Times is not null)
            .Select(b => (b.Booking.PitchId, b.Booking.PitchName, Entry: new PitchEntry(
                TimeOfDay(b.Times!.Value.Start), TimeOfDay(b.Times.Value.End), AllocationSource.Booking, b.Booking.Title)));

        return existing.Concat(proposed).Concat(booked)
            .GroupBy(e => e.PitchId)
            .OrderBy(pitch => pitchOrder.GetValueOrDefault(pitch.Key, int.MaxValue))
            .ThenBy(pitch => pitch.First().PitchName)
            .Select(pitch => new PitchTimeline(
                pitch.Key,
                pitchNames.GetValueOrDefault(pitch.Key) ?? pitch.First().PitchName,
                [.. pitch.Select(e => e.Entry).OrderBy(e => e.Start).ThenBy(e => e.End).ThenBy(e => e.Title, StringComparer.Ordinal)]))
            .ToList();
    }

    private static string FixtureTitle(FixtureDto f) => $"{f.Team.DisplayShortName} v {f.Opponent}";

    /// <summary>A booking running to midnight ends at 23:59 (TimeOnly has no 24:00).</summary>
    private static TimeOnly TimeOfDay(TimeSpan time) => time >= TimeSpan.FromDays(1) ? TimeOnly.MaxValue : TimeOnly.FromTimeSpan(time);
}
