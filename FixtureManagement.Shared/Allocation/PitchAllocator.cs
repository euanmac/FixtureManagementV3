using System.Collections.Immutable;
using FixtureManagement.Shared.Dtos;
using FixtureManagement.Shared.Models;

namespace FixtureManagement.Shared.Allocation;

/// <summary>
/// Suggests a pitch and start time for each home fixture that has none. Pure: the answer depends only on the input,
/// and nothing is changed – the caller saves the result (as unconfirmed allocations).
///
/// Day by day, fixtures are placed one at a time (a fold over an immutable <see cref="DayState"/>):
/// 1. fixtures with a fixed kick-off (team's, else the league's when its earliest and latest kick-off are the same),
///    at exactly that time;
/// 2. then youngest age group first; within an age group the team with the fewest late kick-offs this season goes
///    last (<see cref="AllocationRotation"/>).
/// Everything is played as early as possible: each goes at the earliest time, from the day start, with room for it on
/// any of its pitches (team's pitch, else its age group's); if two pitches tie, the preferred one. Pitches fill back
/// to back. A league's earliest / latest kick-off limit the start; on a pitch without floodlights the game must
/// finish by sunset (less the margin). Bookings and existing allocations take up
/// room; a game takes 1/n of a pitch that holds n games of its size at once (× the number of games side by side).
/// </summary>
public static class PitchAllocator
{
    public static AllocationResult Allocate(AllocationInput input)
    {
        var rules = new Rules(input.Settings);
        return input.Fixtures
            .GroupBy(f => f.Date)
            .OrderBy(day => day.Key)
            .Select(day => AllocateDay(day.Key, day.ToList(), input, rules))
            .Aggregate(AllocationResult.Empty, (all, day) => all.Concat(day));
    }

    private static AllocationResult AllocateDay(DateOnly date, IReadOnlyList<FixtureDto> fixtures, AllocationInput input, Rules rules)
    {
        var unallocated = fixtures.Where(f => f.CanAllocate && f.Allocation is null).ToList();
        var late = AllocationRotation.Count(input.History, date);
        AllocationRotation.LateSlots Late(FixtureDto f) => late.GetValueOrDefault(f.TeamId, AllocationRotation.LateSlots.None);

        var placementOrder = unallocated
            .Where(rules.AutoAllocate)
            .OrderBy(f => rules.KickOff(f) is null)                  // fixed kick-offs first
            .ThenBy(f => rules.KickOff(f))
            .ThenBy(f => f.Team.AgeGroup)                             // youngest first
            .ThenByDescending(f => Late(f).Count)                     // most late slots → earliest
            .ThenByDescending(f => Late(f).Last)                      // never late, or longest ago → latest
            .ThenBy(f => f.Team.DisplayName, StringComparer.Ordinal)  // ties: always the same answer
            .ThenBy(f => f.Id);

        var start = new DayState([.. Existing(date, fixtures, input.Bookings, rules)], [], []);
        var end = placementOrder.Aggregate(start, (state, fixture) => Place(state, fixture, rules));
        return new AllocationResult(end.Allocated, end.NotAllocated,
            [.. unallocated.Where(f => !rules.AutoAllocate(f)).Select(f => f.Id)]);
    }

    private static DayState Place(DayState state, FixtureDto fixture, Rules rules)
    {
        var format = rules.Format(fixture);
        var pitches = rules.PitchesFor(fixture);
        if (pitches.Count == 0)
            return state.NotPlaced(fixture, $"No pitch set up for {fixture.Team.AgeGroup}");

        var suitable = pitches.Where(p => rules.Holds(p, format.Size)).ToList();
        if (suitable.Count == 0)
            return state.NotPlaced(fixture, $"{string.Join(", ", pitches.Select(p => p.Name))} can't take {MatchFormat.SizeName(format.Size)} games");

        var duration = rules.Duration(fixture);
        var window = rules.Window(fixture);
        var slot = suitable
            .Select(pitch => (Pitch: pitch, Start: EarliestStart(state, pitch, rules.Share(pitch, format), duration, window,
                rules.LatestFinish(pitch, fixture.Date), rules)))
            .Where(s => s.Start is not null)
            .OrderBy(s => s.Start)                                    // earliest kick-off on any of its pitches;
            .FirstOrDefault();                                        // a tie keeps preference order (OrderBy is stable)
        if (slot.Start is null)
            return state.NotPlaced(fixture, NoSpace(suitable, window));

        return state.Placed(fixture, slot.Pitch, slot.Start.Value, duration, rules.Share(slot.Pitch, format));
    }

    private static string NoSpace(IReadOnlyList<PitchRule> pitches, KickOffWindow window) =>
        $"No space on {string.Join(", ", pitches.Select(p => p.Name))}" + window.Describe();

    /// <summary>The earliest start on the pitch, within the kick-off window, with room for the whole game, or null.</summary>
    private static TimeSpan? EarliestStart(DayState state, PitchRule pitch, int share, TimeSpan duration, KickOffWindow window,
        TimeSpan latestFinish, Rules rules)
    {
        var used = state.Used.Where(u => u.PitchId == pitch.PitchId).ToList();
        var candidates = used.Select(u => u.End + rules.Gap).Where(t => t > window.Earliest).Prepend(window.Earliest).Distinct().Order();
        return candidates
            .Where(start => start <= window.Latest && start + duration <= latestFinish)
            .Select(start => (TimeSpan?)start)
            .FirstOrDefault(start => Fits(used, start!.Value, start.Value + duration, share, rules.Capacity(pitch), rules.Gap));
    }

    /// <summary>
    /// Whether a game taking <paramref name="share"/> of the pitch fits from start to end. Every game (and booking) is
    /// treated as lasting a changeover gap longer, so consecutive games are at least that far apart. How full the pitch
    /// is only changes when something starts, so it's enough to check at the start and wherever another game starts.
    /// </summary>
    private static bool Fits(IReadOnlyList<Use> used, TimeSpan start, TimeSpan end, int share, int capacity, TimeSpan gap)
    {
        var overlapping = used.Where(u => u.Start < end + gap && start < u.End + gap).ToList();
        return overlapping.Select(u => u.Start).Where(t => t > start).Prepend(start)
            .All(t => overlapping.Where(u => u.Start <= t && t < u.End + gap).Sum(u => u.Share) + share <= capacity);
    }

    /// <summary>What's already on the pitches that day: allocations (kept as they are) and bookings.</summary>
    private static IEnumerable<Use> Existing(DateOnly date, IEnumerable<FixtureDto> fixtures, IEnumerable<BookingDto> bookings, Rules rules)
    {
        var allocations = fixtures
            .Where(f => f.Allocation is not null && f.Allocation.PitchId != Guid.Empty)
            .Select(f => new Use(f.Allocation!.PitchId, f.Allocation.Start.ToTimeSpan(), f.Allocation.Start.ToTimeSpan() + f.Allocation.Duration,
                rules.ShareOfExisting(f.Allocation.PitchId, rules.Format(f))));
        var booked = bookings
            .Select(b => BookingOn(date, b))
            .Where(times => times is not null)
            .Select(times => new Use(times!.Value.PitchId, times.Value.Start, times.Value.End, rules.Capacity(times.Value.PitchId)));
        return allocations.Concat(booked);
    }

    /// <summary>
    /// The part of the booking that falls on the date. A recurring booking is read as the calendar shows it: every
    /// week on its start date's weekday, from its start time to its end time, from its start date to its end date
    /// (inclusive) – not one block from start to end. A one-off booking may span several days.
    /// </summary>
    public static (Guid PitchId, TimeSpan Start, TimeSpan End)? BookingOn(DateOnly date, BookingDto booking)
    {
        if (booking.IsRecurring)
        {
            var first = DateOnly.FromDateTime(booking.Start);
            var last = DateOnly.FromDateTime(booking.End);
            if (date < first || date > last || date.DayOfWeek != first.DayOfWeek)
                return null;
            var from = booking.Start.TimeOfDay;
            var to = booking.End.TimeOfDay;
            if (to <= from) to = TimeSpan.FromDays(1);          // an end time at or before the start: until midnight
            return (booking.PitchId, from, to);
        }

        var dayStart = date.ToDateTime(TimeOnly.MinValue);
        var start = booking.Start - dayStart;
        var end = booking.End - dayStart;
        if (end <= TimeSpan.Zero || start >= TimeSpan.FromDays(1))
            return null;
        return (booking.PitchId, start < TimeSpan.Zero ? TimeSpan.Zero : start, end > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : end);
    }

    /// <summary>When the game may kick off (Earliest = Latest for a fixed kick-off).</summary>
    private sealed record KickOffWindow(TimeSpan Earliest, TimeSpan Latest, bool IsFixed, bool HasLatest)
    {
        public string Describe() =>
            IsFixed ? $" at {Time(Earliest)}"
            : HasLatest ? $" between {Time(Earliest)} and {Time(Latest)}"
            : "";

        private static string Time(TimeSpan t) => TimeOnly.FromTimeSpan(t).ToString("HH:mm");
    }

    /// <summary>Something taking up <see cref="Share"/> of a pitch (out of <see cref="Rules.Capacity"/>) from Start to End.</summary>
    private sealed record Use(Guid PitchId, TimeSpan Start, TimeSpan End, int Share);

    /// <summary>One day's allocating so far. Each placement returns a new state.</summary>
    private sealed record DayState(ImmutableList<Use> Used, ImmutableList<ProposedAllocation> Allocated, ImmutableList<UnallocatedFixture> NotAllocated)
    {
        public DayState Placed(FixtureDto fixture, PitchRule pitch, TimeSpan start, TimeSpan duration, int share) => this with
        {
            Used = Used.Add(new Use(pitch.PitchId, start, start + duration, share)),
            Allocated = Allocated.Add(new ProposedAllocation(fixture.Id, pitch.PitchId, pitch.Name, TimeOnly.FromTimeSpan(start), duration)),
        };

        public DayState NotPlaced(FixtureDto fixture, string reason) =>
            this with { NotAllocated = NotAllocated.Add(new UnallocatedFixture(fixture.Id, reason)) };
    }

    /// <summary>The settings, looked up per fixture: team → league / age group → defaults.</summary>
    private sealed class Rules(AllocationSettings settings)
    {
        private readonly Dictionary<Guid, PitchRule> pitches = settings.Pitches.ToDictionary(p => p.PitchId);
        private readonly Dictionary<AgeGroup, AgeGroupRule> ageGroups = settings.AgeGroups.ToDictionary(a => a.AgeGroup);
        private readonly Dictionary<League, LeagueRule> leagues = settings.Leagues.ToDictionary(l => l.League);
        private readonly Dictionary<Guid, TeamRule> teams = settings.Teams.ToDictionary(t => t.TeamId);

        public TimeSpan DayStart => settings.DayStart.ToTimeSpan();
        public TimeSpan Gap => settings.ChangeoverGap;

        private TeamRule? Team(FixtureDto f) => teams.GetValueOrDefault(f.TeamId);
        private LeagueRule? League(FixtureDto f) => leagues.GetValueOrDefault(f.Team.League);
        private AgeGroupRule? AgeGroup(FixtureDto f) => ageGroups.GetValueOrDefault(f.Team.AgeGroup);

        public bool AutoAllocate(FixtureDto f) => Team(f)?.AutoAllocate ?? League(f)?.AutoAllocate ?? true;

        /// <summary>A fixed kick-off: the team's, else the league's (earliest = latest). Null = any time in the window.</summary>
        public TimeSpan? KickOff(FixtureDto f) => (Team(f)?.KickOff ?? League(f)?.FixedKickOff)?.ToTimeSpan();

        public KickOffWindow Window(FixtureDto f)
        {
            var fixedTime = KickOff(f);
            if (fixedTime is not null) return new KickOffWindow(fixedTime.Value, fixedTime.Value, IsFixed: true, HasLatest: true);
            var league = League(f);
            var leagueEarliest = league?.EarliestKickOff?.ToTimeSpan();
            var earliest = leagueEarliest is not null && leagueEarliest.Value > DayStart ? leagueEarliest.Value : DayStart;
            var latest = league?.LatestKickOff?.ToTimeSpan();
            return new KickOffWindow(earliest, latest ?? TimeSpan.FromDays(1), IsFixed: false, HasLatest: latest is not null);
        }

        /// <summary>Floodlit: midnight. Otherwise sunset that day, less the margin.</summary>
        public TimeSpan LatestFinish(PitchRule pitch, DateOnly date)
        {
            if (pitch.Floodlit) return TimeSpan.FromDays(1);
            var sunset = Sunset.On(date, settings.Latitude, settings.Longitude);
            return sunset is null ? TimeSpan.FromDays(1) : sunset.Value.ToTimeSpan() - settings.SunsetMargin;
        }

        public MatchFormat Format(FixtureDto f) =>
            Team(f)?.Format ?? AgeGroup(f)?.Format ?? new MatchFormat(TeamRules.TeamSize(f.Team.AgeGroup));

        public TimeSpan Duration(FixtureDto f) => AgeGroup(f)?.Duration ?? AllocationSettings.DefaultDuration;

        /// <summary>The team's own pitch, else its age group's in order of preference – only those that can be allocated.</summary>
        public IReadOnlyList<PitchRule> PitchesFor(FixtureDto f)
        {
            var teamPitch = Team(f)?.PitchId;
            IEnumerable<Guid> ids = teamPitch is null ? AgeGroup(f)?.Pitches ?? [] : [teamPitch.Value];
            return [.. ids.Select(id => pitches.GetValueOrDefault(id)).OfType<PitchRule>().Where(p => p.CanAllocate)];
        }

        public bool Holds(PitchRule pitch, TeamSize size) => pitch.GamesAtOnce.GetValueOrDefault(size) > 0;

        /// <summary>A pitch is split into Capacity equal parts: the least common multiple of its games-at-once numbers
        /// (Large 3G with 4, 2 and 1 → 4 parts: a 5v5 takes 1, a 7v7 2, a 9v9 all 4). Whole numbers – no rounding.</summary>
        public int Capacity(PitchRule pitch) =>
            pitch.GamesAtOnce.Values.Where(n => n > 0).Aggregate(1, (lcm, n) => lcm / Gcd(lcm, n) * n);

        public int Capacity(Guid pitchId) => pitches.TryGetValue(pitchId, out var pitch) ? Capacity(pitch) : 1;

        public int Share(PitchRule pitch, MatchFormat format) => Capacity(pitch) / pitch.GamesAtOnce[format.Size] * format.Games;

        /// <summary>An existing allocation of a size the pitch isn't set up for takes the whole pitch.</summary>
        public int ShareOfExisting(Guid pitchId, MatchFormat format)
        {
            var pitch = pitches.GetValueOrDefault(pitchId);
            return pitch is null || !Holds(pitch, format.Size) ? Capacity(pitchId) : Share(pitch, format);
        }

        private static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);
    }
}
