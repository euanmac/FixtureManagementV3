using System.Collections.Immutable;
using FixtureManagement.Shared.Dtos;
using FixtureManagement.Shared.Models;

namespace FixtureManagement.Shared.Allocation;

/// <summary>
/// Suggests a pitch and start time for each home fixture that has none. Pure: the answer depends only on the input,
/// and nothing is changed – the caller saves the result (as unconfirmed allocations).
///
/// Each day:
/// 1. Fixed kick-offs (team's, else the league's when its earliest and latest kick-off are the same) go first, at
///    exactly that time, on the most preferred of their pitches with room.
/// 2. Every other game is given a pitch. Each pitch's timetable is then built <b>youngest first</b>: games go in age
///    order (within an age group the team due the late slot last – <see cref="AllocationRotation"/>), each at the
///    earliest time with room that isn't before the previous game on that pitch. Games of the same start can share
///    a pitch (e.g. two 9v9s on a 3G that holds two).
/// 3. Which pitch each game gets is found by trying the combinations (<see cref="BestDay"/>), keeping the best day:
///    most games placed, then the earliest last kick-off, then the earliest kick-offs overall, then the earliest finish
///    of the last game, then the most preferred pitches.
///
/// Always: a game goes only on its pitches (team's pitch, else its age group's), within its league's kick-off window,
/// finishing by sunset on a pitch without floodlights. Bookings and existing allocations take up room; a game takes
/// 1/n of a pitch that holds n games of its size at once (× games side by side).
/// </summary>
public static class PitchAllocator
{
    /// <summary>Most partial plans tried per day – a safety limit; normal days need far fewer.</summary>
    private const int MaxSteps = 200_000;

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
        // Youngest first; within an age group the team due the late slot comes last.
        var youngestFirst = auto
            .Where(f => rules.KickOff(f) is null)
            .OrderBy(f => f.Team.AgeGroup)
            .ThenByDescending(f => Late(f).Count)                     // most late slots → earliest
            .ThenByDescending(f => Late(f).Last)                      // never late, or longest ago → latest
            .ThenBy(f => f.Team.DisplayName, StringComparer.Ordinal)  // ties: always the same answer
            .ThenBy(f => f.Id)
            .ToList();

        var state = new DayState([.. Existing(date, fixtures, input.Bookings, rules)], [], [], []);
        foreach (var fixture in fixedTimes)
            state = PlaceFixed(state, fixture, rules);

        var best = BestDay(state, youngestFirst, rules);
        return new AllocationResult(best.Allocated, best.NotAllocated,
            [.. unallocated.Where(f => !rules.AutoAllocate(f)).Select(f => f.Id)]);
    }

    // ---------- checking allocations already made ----------

    /// <summary>
    /// Checks the allocations already in <paramref name="input"/> against the settings – for ones made by hand, or
    /// before something changed. Per allocation: a pitch its team / age group doesn't use, a pitch not set up for its
    /// match size, a clash with another game or a booking (more on the pitch at once than it holds), finishing after
    /// sunset on an unlit pitch, or a kick-off outside its team's / league's times. Nothing is changed.
    /// </summary>
    public static IReadOnlyList<AllocationProblem> Check(AllocationInput input)
    {
        var rules = new Rules(input.Settings);
        var problems = new List<AllocationProblem>();
        foreach (var day in input.Fixtures.GroupBy(f => f.Date))
        {
            var allocated = day.Where(f => f.Allocation is not null && f.Allocation.PitchId != Guid.Empty).ToList();
            var games = allocated.Select(f => (Fixture: f, Use: new Use(f.Allocation!.PitchId, f.Allocation.Start.ToTimeSpan(),
                f.Allocation.Start.ToTimeSpan() + f.Allocation.Duration, rules.ShareOfExisting(f.Allocation.PitchId, rules.Format(f)),
                rules.Format(f).Size))).ToList();
            var booked = input.Bookings
                .Select(b => (Booking: b, Times: BookingOn(day.Key, b)))
                .Where(b => b.Times is not null)
                .Select(b => (b.Booking, Use: new Use(b.Times!.Value.PitchId, b.Times.Value.Start, b.Times.Value.End, rules.Capacity(b.Times.Value.PitchId))))
                .ToList();

            foreach (var (fixture, use) in games)
            {
                var pitch = rules.Pitch(use.PitchId);
                if (pitch is null) continue;   // a pitch the settings don't know – nothing to check against
                var format = rules.Format(fixture);
                void Add(string problem) => problems.Add(new AllocationProblem(fixture.Id, problem));

                var allowed = rules.AllowedPitchIds(fixture);
                if (allowed.Count > 0 && !allowed.Contains(pitch.PitchId))
                    Add($"{pitch.Name} isn't one of its pitches ({string.Join(", ", allowed.Select(id => rules.Pitch(id)?.Name).OfType<string>())})");
                if (pitch.GamesAtOnce.Count > 0 && !rules.Holds(pitch, format.Size))
                    Add($"{pitch.Name} isn't set up for {MatchFormat.SizeName(format.Size)} games");

                var others = games.Where(g => g.Fixture.Id != fixture.Id && g.Use.PitchId == pitch.PitchId)
                    .Select(g => (Label: $"{g.Fixture.Team.DisplayShortName} {Times(g.Use)}", g.Use))
                    .Concat(booked.Where(b => b.Use.PitchId == pitch.PitchId).Select(b => (Label: $"booking \"{b.Booking.Title}\" {Times(b.Use)}", b.Use)))
                    .ToList();
                if (!Fits([.. others.Select(o => o.Use)], use.Start, use.End, use.Share, rules.Capacity(pitch), rules.Gap))
                {
                    var overlapping = others.Where(o => o.Use.Start < use.End && use.Start < o.Use.End).Select(o => o.Label).ToList();
                    Add(overlapping.Count > 0
                        ? $"Clashes on {pitch.Name} with {string.Join(", ", overlapping)}"
                        : $"Less than the {rules.Gap.TotalMinutes:0} minute changeover on {pitch.Name}");
                }

                var latestFinish = rules.LatestFinish(pitch, fixture.Date);
                if (use.End > latestFinish)
                    Add($"Finishes {Time(use.End)}, after sunset{(input.Settings.SunsetMargin > TimeSpan.Zero ? $" less {input.Settings.SunsetMargin.TotalMinutes:0} min" : "")} ({Time(latestFinish)}) – {pitch.Name} has no floodlights");

                var kickOff = rules.KickOffProblem(fixture, use.Start);
                if (kickOff is not null) Add(kickOff);
            }
        }
        return problems;
    }

    /// <summary>Home fixtures without a pitch that "Allocate this week" leaves alone (auto-allocate off for the team or
    /// league) – to be allocated by hand. Reads the settings only; nothing is allocated.</summary>
    public static IReadOnlyList<Guid> ByHand(AllocationInput input)
    {
        var rules = new Rules(input.Settings);
        return [.. input.Fixtures.Where(f => f.CanAllocate && f.Allocation is null && !rules.AutoAllocate(f)).Select(f => f.Id)];
    }

    private static string Time(TimeSpan t) => TimeOnly.FromTimeSpan(t).ToString("HH:mm");
    private static string Times(Use use) => $"{Time(use.Start)}–{Time(use.End)}";

    // ---------- choosing pitches ----------

    /// <summary>
    /// Plans the games without a fixed kick-off by trying pitch combinations, youngest game first: each game tries
    /// each of its pitches where it fits (earliest start first, then preferred pitch), then the next game, and so on.
    /// A partial plan is dropped as soon as it can't beat the best complete plan found so far (it already has more
    /// games left out, or a later last kick-off, or – equal on those – kick-offs adding up to as much; adding games
    /// only makes these worse). The first complete plan is the simple "earliest start" one, so even if the step limit is
    /// reached the answer is never worse than that.
    /// </summary>
    private static DayState BestDay(DayState start, IReadOnlyList<FixtureDto> games, Rules rules)
    {
        var choices = games.Select(g => Suitable(g, rules)).ToList();
        DayState? best = null;
        DayScore? bestScore = null;
        var steps = 0;

        void Try(int i, DayState state, ImmutableDictionary<Guid, TimeSpan> lastStart)
        {
            if (i == games.Count)
            {
                var score = DayScore.Of(state);
                if (bestScore is null || score.CompareTo(bestScore) < 0) (best, bestScore) = (state, score);
                return;
            }
            if (bestScore is not null && DayScore.Of(state).CannotBeat(bestScore)) return;
            if (++steps > MaxSteps && best is not null) return;

            var game = games[i];
            if (choices[i].Problem is not null)
            {
                Try(i + 1, state.NotPlaced(game, choices[i].Problem!), lastStart);
                return;
            }
            var format = rules.Format(game);
            var duration = rules.Duration(game);
            var window = rules.Window(game);
            var options = choices[i].Pitches
                .Select((pitch, preference) => (Pitch: pitch, Preference: preference,
                    Start: Starts(state, pitch, rules.Share(pitch, format), duration, window,
                        lastStart.GetValueOrDefault(pitch.PitchId), rules.LatestFinish(pitch, game.Date), rules)
                        .Cast<TimeSpan?>().FirstOrDefault()))
                .Where(o => o.Start is not null)
                .OrderBy(o => o.Start).ThenBy(o => o.Preference)
                .ToList();
            if (options.Count == 0)
            {
                Try(i + 1, state.NotPlaced(game, NoSpace(choices[i].Pitches, window)), lastStart);
                return;
            }
            foreach (var (pitch, preference, startTime) in options)
                Try(i + 1,
                    state.Placed(game, pitch, startTime!.Value, duration, rules.Share(pitch, format), format.Size, preference),
                    lastStart.SetItem(pitch.PitchId, startTime.Value));
        }

        Try(0, start, ImmutableDictionary<Guid, TimeSpan>.Empty);
        return best!;
    }

    /// <summary>The pitches a game can go on (preferred first), or why there are none.</summary>
    private sealed record Choices(IReadOnlyList<PitchRule> Pitches, string? Problem);

    private static Choices Suitable(FixtureDto fixture, Rules rules)
    {
        var format = rules.Format(fixture);
        var pitches = rules.PitchesFor(fixture);
        if (pitches.Count == 0)
            return new([], $"No pitch set up for {fixture.Team.AgeGroup}");
        var suitable = pitches.Where(p => rules.Holds(p, format.Size)).ToList();
        return suitable.Count == 0
            ? new([], $"{string.Join(", ", pitches.Select(p => p.Name))} can't take {MatchFormat.SizeName(format.Size)} games")
            : new(suitable, null);
    }

    /// <summary>A fixed kick-off: the most preferred of its pitches with room at exactly that time.</summary>
    private static DayState PlaceFixed(DayState state, FixtureDto fixture, Rules rules)
    {
        var choices = Suitable(fixture, rules);
        if (choices.Problem is not null) return state.NotPlaced(fixture, choices.Problem);
        var format = rules.Format(fixture);
        var duration = rules.Duration(fixture);
        var window = rules.Window(fixture);
        foreach (var (pitch, preference) in choices.Pitches.Select((p, i) => (p, i)))
        {
            var share = rules.Share(pitch, format);
            if (Starts(state, pitch, share, duration, window, TimeSpan.Zero, rules.LatestFinish(pitch, fixture.Date), rules).Any())
                return state.Placed(fixture, pitch, window.Earliest, duration, share, format.Size, preference);
        }
        return state.NotPlaced(fixture, NoSpace(choices.Pitches, window));
    }

    /// <summary>
    /// How good a day's schedule is: compared field by field, smaller is better – games left out, the last kick-off,
    /// all kick-offs added up (so every team starts as early as possible), the last finish, then pitch preferences
    /// (0 = everyone on their first choice).
    /// </summary>
    private sealed record DayScore(int NotPlaced, TimeSpan LastKickOff, double TotalKickOff, TimeSpan LastFinish, int Preferences)
        : IComparable<DayScore>
    {
        public static DayScore Of(DayState state)
        {
            var placed = state.Placements;
            return new DayScore(
                state.NotAllocated.Count,
                placed.Count == 0 ? TimeSpan.Zero : placed.Max(p => p.Start),
                placed.Sum(p => p.Start.TotalMinutes),
                placed.Count == 0 ? TimeSpan.Zero : placed.Max(p => p.End),
                placed.Sum(p => p.Preference));
        }

        public int CompareTo(DayScore? other)
        {
            if (other is null) return -1;
            var c = NotPlaced.CompareTo(other.NotPlaced);
            if (c == 0) c = LastKickOff.CompareTo(other.LastKickOff);
            if (c == 0) c = TotalKickOff.CompareTo(other.TotalKickOff);
            if (c == 0) c = LastFinish.CompareTo(other.LastFinish);
            if (c == 0) c = Preferences.CompareTo(other.Preferences);
            return c;
        }

        /// <summary>For a partial plan with games still to place: each one either is left out or adds a kick-off, so
        /// if it's already level with or behind <paramref name="best"/> on those it can't end up better.</summary>
        public bool CannotBeat(DayScore best)
        {
            if (NotPlaced != best.NotPlaced) return NotPlaced > best.NotPlaced;
            if (LastKickOff != best.LastKickOff) return LastKickOff > best.LastKickOff;
            return TotalKickOff >= best.TotalKickOff;
        }
    }

    private static string NoSpace(IReadOnlyList<PitchRule> pitches, KickOffWindow window) =>
        $"No space on {string.Join(", ", pitches.Select(p => p.Name))}" + window.Describe();

    /// <summary>Starts on the pitch, earliest first, within the kick-off window, not before
    /// <paramref name="notBefore"/>, and with room for the whole game: the earliest allowed time, or when something
    /// else on the pitch finishes.</summary>
    private static IEnumerable<TimeSpan> Starts(DayState state, PitchRule pitch, int share, TimeSpan duration, KickOffWindow window,
        TimeSpan notBefore, TimeSpan latestFinish, Rules rules)
    {
        var used = state.Used.Where(u => u.PitchId == pitch.PitchId).ToList();
        var earliest = window.Earliest > notBefore ? window.Earliest : notBefore;
        return used.Select(u => u.End + rules.Gap).Where(t => t > earliest).Prepend(earliest).Distinct().Order()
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

        public PitchRule? Pitch(Guid pitchId) => pitches.GetValueOrDefault(pitchId);

        /// <summary>The team's own pitch, else its age group's – including pitches not used for automatic allocation
        /// (a game put there by hand is fine). Empty = no pitches set, so anything goes.</summary>
        public IReadOnlyList<Guid> AllowedPitchIds(FixtureDto f)
        {
            var teamPitch = Team(f)?.PitchId;
            return teamPitch is null ? AgeGroup(f)?.Pitches ?? [] : [teamPitch.Value];
        }

        /// <summary>A kick-off that isn't the team's / league's fixed time, or is outside the league's earliest–latest
        /// times (the day start isn't checked: games by hand may start earlier). Null = fine.</summary>
        public string? KickOffProblem(FixtureDto f, TimeSpan start)
        {
            static string T(TimeSpan t) => TimeOnly.FromTimeSpan(t).ToString("HH:mm");
            var teamTime = Team(f)?.KickOff?.ToTimeSpan();
            if (teamTime is not null)
                return start == teamTime ? null : $"Kicks off {T(start)} – the team's kick-off is {T(teamTime.Value)}";
            var league = League(f);
            var earliest = league?.EarliestKickOff?.ToTimeSpan();
            var latest = league?.LatestKickOff?.ToTimeSpan();
            if (earliest is not null && earliest == latest)
                return start == earliest ? null : $"Kicks off {T(start)} – the league's kick-off is {T(earliest.Value)}";
            if (earliest is not null && start < earliest)
                return $"Kicks off {T(start)} – before the league's earliest ({T(earliest.Value)})";
            if (latest is not null && start > latest)
                return $"Kicks off {T(start)} – after the league's latest ({T(latest.Value)})";
            return null;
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
