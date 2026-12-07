using System.Collections.Immutable;
using FixtureManagement.Shared.Dtos;
using FixtureManagement.Shared.Models;

namespace FixtureManagement.Shared.Allocation;

/// <summary>
/// Suggests a pitch and start time for each home fixture that has none. Pure: the answer depends only on the input
/// (shuffles use fixed seeds), and nothing is changed – the caller saves the result (as unconfirmed allocations).
///
/// Each day is planned to finish as early as possible. Several schedules are built – youngest first, same sizes
/// together, biggest first, and many shuffled orders – each by placing fixtures one at a time (a fold over an
/// immutable <see cref="DayState"/>), then the best is improved by swapping neighbours. The best schedule has, in turn:
/// 1. the most fixtures placed; 2. the earliest finish of its last game; 3. the fewest times an older age group plays
/// before a younger one on the same pitch; 4. the earliest finishes overall; 5. the most preferred pitches.
///
/// Always: fixed kick-offs (team's, else the league's when its earliest and latest kick-off are the same) are placed
/// first at exactly that time; within an age group the team due the late slot is placed last
/// (<see cref="AllocationRotation"/>); a game goes only on its pitches (team's pitch, else its age group's), within
/// its league's kick-off window, finishing by sunset on a pitch without floodlights. Bookings and existing
/// allocations take up room; a game takes 1/n of a pitch that holds n games of its size at once (× games side by side).
/// </summary>
public static class PitchAllocator
{
    /// <summary>Shuffled placement orders tried per day, and neighbour swaps tried on the best one.</summary>
    private const int ShuffledOrders = 120;
    private const int Swaps = 200;

    /// <summary>Start times considered per pitch for one game (the earliest few with room).</summary>
    private const int StartsPerPitch = 4;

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
        var auto = unallocated.Where(rules.AutoAllocate).ToList();

        var fixedTimes = auto
            .Where(f => rules.KickOff(f) is not null)
            .OrderBy(f => rules.KickOff(f))
            .ThenBy(f => f.Team.AgeGroup)
            .ThenBy(f => f.Team.DisplayName, StringComparer.Ordinal)
            .ThenBy(f => f.Id)
            .ToList();
        // One queue per age group, youngest first; within it the team due the late slot comes last.
        var queues = auto
            .Where(f => rules.KickOff(f) is null)
            .GroupBy(f => f.Team.AgeGroup)
            .OrderBy(g => g.Key)
            .Select(g => g
                .OrderByDescending(f => Late(f).Count)                     // most late slots → earliest
                .ThenByDescending(f => Late(f).Last)                       // never late, or longest ago → latest
                .ThenBy(f => f.Team.DisplayName, StringComparer.Ordinal)   // ties: always the same answer
                .ThenBy(f => f.Id)
                .ToList())
            .ToList();

        var start = new DayState([.. Existing(date, fixtures, input.Bookings, rules)], [], [], []);
        var best = Search(start, fixedTimes, queues, rules, seed: date.DayNumber);
        return new AllocationResult(best.Allocated, best.NotAllocated,
            [.. unallocated.Where(f => !rules.AutoAllocate(f)).Select(f => f.Id)]);
    }

    // ---------- searching for the day's best schedule ----------

    /// <summary>Picks where a game goes from the places it could go (each a pitch and a start with room).</summary>
    private delegate Option Chooser(IReadOnlyList<Option> options);

    /// <summary>The earliest start; a tie goes to the preferred pitch.</summary>
    private static Option Earliest(IReadOnlyList<Option> options) =>
        options.OrderBy(o => o.Start).ThenBy(o => o.Preference).First();

    /// <summary>Beside a game of the same size starting at the same time, if there's such a place; else the earliest.</summary>
    private static Option SameSizeTogether(IReadOnlyList<Option> options) =>
        options.Where(o => o.BesideSameSize).OrderBy(o => o.Start).ThenBy(o => o.Preference).FirstOrDefault() ?? Earliest(options);

    /// <summary>Mostly the earliest, sometimes another – to find schedules the fixed rules miss.</summary>
    private static Chooser Sometimes(Random random) =>
        options => random.NextDouble() < 0.6 ? Earliest(options) : options[random.Next(options.Count)];

    private static DayState Search(DayState start, IReadOnlyList<FixtureDto> fixedTimes, IReadOnlyList<List<FixtureDto>> queues,
        Rules rules, int seed)
    {
        DayState Run(IReadOnlyList<FixtureDto> order, Chooser choose) =>
            fixedTimes.Concat(order).Aggregate(start, (state, fixture) => Place(state, fixture, rules, choose));

        var youngestFirst = queues.SelectMany(q => q).ToList();
        var best = Run(youngestFirst, Earliest);
        if (youngestFirst.Count == 0) return best;
        var bestScore = DayScore.Of(best);
        IReadOnlyList<FixtureDto> bestOrder = youngestFirst;

        // Only a strictly better schedule replaces the best, so ties keep the plain youngest-first answer.
        void Try(IReadOnlyList<FixtureDto> order, Chooser choose)
        {
            var state = Run(order, choose);
            var score = DayScore.Of(state);
            if (score.CompareTo(bestScore) >= 0) return;
            (best, bestScore, bestOrder) = (state, score, order);
        }

        Chooser[] choosers = [Earliest, SameSizeTogether];
        int SizeRank(List<FixtureDto> queue) => TeamRules.TeamSizes.ToList().IndexOf(rules.Format(queue[0]).Size);
        IReadOnlyList<FixtureDto>[] plainOrders =
        [
            youngestFirst,
            [.. queues.OrderBy(SizeRank).SelectMany(q => q)],                     // same sizes together, smallest first
            [.. queues.OrderByDescending(SizeRank).SelectMany(q => q)],           // biggest first
            [.. queues.AsEnumerable().Reverse().SelectMany(q => q)],              // oldest first
        ];
        foreach (var order in plainOrders)
            foreach (var choose in choosers)
                Try(order, choose);

        var random = new Random(seed);
        for (var i = 0; i < ShuffledOrders; i++)
        {
            var order = Shuffle(queues, random);
            foreach (var choose in choosers)
                Try(order, choose);
            Try(order, Sometimes(new Random(random.Next())));
        }

        // Improve the best order by swapping neighbours from different age groups (an age group keeps its own order).
        for (var i = 0; i < Swaps && bestOrder.Count > 1; i++)
        {
            var order = bestOrder.ToList();
            var k = random.Next(order.Count - 1);
            if (order[k].Team.AgeGroup == order[k + 1].Team.AgeGroup) continue;
            (order[k], order[k + 1]) = (order[k + 1], order[k]);
            foreach (var choose in choosers)
                Try(order, choose);
        }
        return best;
    }

    /// <summary>A random merge of the age group queues, keeping each queue's own order.</summary>
    private static List<FixtureDto> Shuffle(IReadOnlyList<List<FixtureDto>> queues, Random random)
    {
        var next = new int[queues.Count];
        var left = queues.Sum(q => q.Count);
        var order = new List<FixtureDto>(left);
        for (; left > 0; left--)
        {
            var pick = random.Next(left);
            var q = 0;
            while (pick >= queues[q].Count - next[q]) { pick -= queues[q].Count - next[q]; q++; }
            order.Add(queues[q][next[q]++]);
        }
        return order;
    }

    /// <summary>How good a day's schedule is: compared field by field, smaller is better.</summary>
    private sealed record DayScore(int NotPlaced, TimeSpan LastFinish, int OlderFirst, double TotalFinish, int Preferences)
        : IComparable<DayScore>
    {
        public static DayScore Of(DayState state)
        {
            var placed = state.Placements;
            var olderFirst = 0;
            foreach (var a in placed)
                foreach (var b in placed)
                    if (a.PitchId == b.PitchId && a.Start < b.Start && a.AgeGroup > b.AgeGroup)
                        olderFirst++;
            return new DayScore(
                state.NotAllocated.Count,
                placed.Count == 0 ? TimeSpan.Zero : placed.Max(p => p.End),
                olderFirst,
                placed.Sum(p => p.End.TotalMinutes),
                placed.Sum(p => p.Preference));
        }

        public int CompareTo(DayScore? other)
        {
            if (other is null) return -1;
            var c = NotPlaced.CompareTo(other.NotPlaced);
            if (c == 0) c = LastFinish.CompareTo(other.LastFinish);
            if (c == 0) c = OlderFirst.CompareTo(other.OlderFirst);
            if (c == 0) c = TotalFinish.CompareTo(other.TotalFinish);
            if (c == 0) c = Preferences.CompareTo(other.Preferences);
            return c;
        }
    }

    // ---------- placing one game ----------

    /// <summary>A place a game could go: a pitch (with its preference, 0 = first) and a start with room for it.</summary>
    private sealed record Option(PitchRule Pitch, int Preference, TimeSpan Start, int Share, bool BesideSameSize);

    private static DayState Place(DayState state, FixtureDto fixture, Rules rules, Chooser choose)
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
        var options = suitable
            .SelectMany((pitch, preference) =>
            {
                var share = rules.Share(pitch, format);
                return Starts(state, pitch, share, duration, window, rules.LatestFinish(pitch, fixture.Date), rules)
                    .Take(StartsPerPitch)
                    .Select(start => new Option(pitch, preference, start, share,
                        state.Used.Any(u => u.PitchId == pitch.PitchId && u.Start == start && u.Size == format.Size)));
            })
            .ToList();
        if (options.Count == 0)
            return state.NotPlaced(fixture, NoSpace(suitable, window));

        var chosen = choose(options);
        return state.Placed(fixture, chosen.Pitch, chosen.Start, duration, chosen.Share, format.Size, chosen.Preference);
    }

    private static string NoSpace(IReadOnlyList<PitchRule> pitches, KickOffWindow window) =>
        $"No space on {string.Join(", ", pitches.Select(p => p.Name))}" + window.Describe();

    /// <summary>Starts on the pitch, earliest first, within the kick-off window and with room for the whole game:
    /// the window's start, or when something else on the pitch finishes.</summary>
    private static IEnumerable<TimeSpan> Starts(DayState state, PitchRule pitch, int share, TimeSpan duration, KickOffWindow window,
        TimeSpan latestFinish, Rules rules)
    {
        var used = state.Used.Where(u => u.PitchId == pitch.PitchId).ToList();
        return used.Select(u => u.End + rules.Gap).Where(t => t > window.Earliest).Prepend(window.Earliest).Distinct().Order()
            .Where(start => start <= window.Latest && start + duration <= latestFinish)
            .Where(start => Fits(used, start, start + duration, share, rules.Capacity(pitch), rules.Gap));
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
                rules.ShareOfExisting(f.Allocation.PitchId, rules.Format(f)), rules.Format(f).Size));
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

    /// <summary>Something taking up <see cref="Share"/> of a pitch (out of <see cref="Rules.Capacity"/>) from Start to End;
    /// Size is the match size of a game (null for a booking).</summary>
    private sealed record Use(Guid PitchId, TimeSpan Start, TimeSpan End, int Share, TeamSize? Size = null);

    /// <summary>A game this run placed, for scoring the day.</summary>
    private sealed record Placement(Guid PitchId, TimeSpan Start, TimeSpan End, AgeGroup AgeGroup, int Preference);

    /// <summary>One day's allocating so far. Each placement returns a new state.</summary>
    private sealed record DayState(ImmutableList<Use> Used, ImmutableList<Placement> Placements,
        ImmutableList<ProposedAllocation> Allocated, ImmutableList<UnallocatedFixture> NotAllocated)
    {
        public DayState Placed(FixtureDto fixture, PitchRule pitch, TimeSpan start, TimeSpan duration, int share, TeamSize size, int preference) => this with
        {
            Used = Used.Add(new Use(pitch.PitchId, start, start + duration, share, size)),
            Placements = Placements.Add(new Placement(pitch.PitchId, start, start + duration, fixture.Team.AgeGroup, preference)),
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
