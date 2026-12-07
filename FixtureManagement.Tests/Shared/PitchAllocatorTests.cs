using FixtureManagement.Shared.Allocation;

namespace FixtureManagement.Tests.Shared;

public class PitchAllocatorTests
{
    private static readonly DateOnly Sun = new(2026, 12, 6);

    private static readonly PitchRule Large3G = new()
    {
        PitchId = Guid.NewGuid(), Name = "Large 3G",
        GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._5v5] = 4, [TeamSize._7v7] = 2, [TeamSize._9v9] = 1 },
    };
    private static readonly PitchRule Pitch2 = new()
    {
        PitchId = Guid.NewGuid(), Name = "Pitch 2", GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._9v9] = 1 },
    };
    private static readonly PitchRule Stadium = new()
    {
        PitchId = Guid.NewGuid(), Name = "Stadium", CanAllocate = false, GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._11v11] = 1 },
    };

    private static readonly AllocationSettings Settings = new()
    {
        Pitches = [Large3G, Pitch2, Stadium],
        AgeGroups =
        [
            new() { AgeGroup = AgeGroup.U6, Pitches = [Large3G.PitchId] },
            new() { AgeGroup = AgeGroup.U8, Pitches = [Large3G.PitchId], Format = new MatchFormat(TeamSize._5v5, 2) },
            new() { AgeGroup = AgeGroup.U9, Pitches = [Large3G.PitchId] },
            new() { AgeGroup = AgeGroup.U11, Pitches = [Pitch2.PitchId, Large3G.PitchId] },
            new() { AgeGroup = AgeGroup.Adult, Pitches = [Stadium.PitchId], Duration = TimeSpan.FromMinutes(120) },
        ],
    };

    private static TeamSummaryDto Team(string name, AgeGroup ageGroup, League league = League.SouthBucksMini) =>
        new() { Id = Guid.NewGuid(), Name = name, AgeGroup = ageGroup, League = league };

    private static FixtureDto Home(TeamSummaryDto team, DateOnly? date = null, FixtureAllocationDto? allocation = null) => new()
    {
        Id = Guid.NewGuid(), TeamId = team.Id, Team = team, Date = date ?? Sun, IsHome = true,
        Opponent = $"{team.Name} Rivals", FixtureType = FixtureType.League, Allocation = allocation,
    };

    private static AllocationResult Allocate(IReadOnlyList<FixtureDto> fixtures, IReadOnlyList<FixtureDto>? history = null,
        AllocationSettings? settings = null) =>
        PitchAllocator.Allocate(new AllocationInput { Fixtures = fixtures, History = history ?? [], Settings = settings ?? Settings });

    private static string Slot(AllocationResult result, FixtureDto fixture)
    {
        var a = result.Allocated.Single(a => a.FixtureId == fixture.Id);
        return $"{a.PitchName} {a.Start:HH:mm}";
    }

    [Fact]
    public void Youngest_go_first_and_the_pitch_fills_back_to_back_from_half_past_nine()
    {
        var u11 = Home(Team("Owls", AgeGroup.U11));
        var u9 = Home(Team("Bats", AgeGroup.U9));
        var u6 = Home(Team("Ants", AgeGroup.U6));
        var settings = Settings with { AgeGroups = [.. Settings.AgeGroups.Where(a => a.AgeGroup != AgeGroup.U11),
            new() { AgeGroup = AgeGroup.U11, Pitches = [Large3G.PitchId] }] };      // all three on the 3G

        var result = Allocate([u11, u9, u6], settings: settings);

        // The U6 5v5 and U9 7v7 share the 3G (¼ + ½); the U11 9v9 needs all of it, so it waits for them.
        Assert.Equal("Large 3G 09:30", Slot(result, u6));
        Assert.Equal("Large 3G 09:30", Slot(result, u9));
        Assert.Equal("Large 3G 11:00", Slot(result, u11));
    }

    [Fact]
    public void Four_5v5_games_share_the_3G_and_a_U8_double_takes_two_of_the_spaces()
    {
        var u6s = Enumerable.Range(1, 3).Select(i => Home(Team($"U6 {i}", AgeGroup.U6))).ToList();
        var u8 = Home(Team("Doubles", AgeGroup.U8));                                   // 5v5 × 2

        var result = Allocate([.. u6s, u8]);

        // 3 U6 games fill three quarters at 09:30; the U8 double needs two quarters, so it waits.
        Assert.All(u6s, f => Assert.Equal("Large 3G 09:30", Slot(result, f)));
        Assert.Equal("Large 3G 11:00", Slot(result, u8));
    }

    [Fact]
    public void Games_go_as_early_as_possible_on_any_of_their_pitches_and_the_preferred_pitch_wins_a_tie()
    {
        var first = Home(Team("Owls", AgeGroup.U11));
        var second = Home(Team("Rooks", AgeGroup.U11));

        var result = Allocate([first, second]);

        // Both pitches are free at 09:30, so Owls get Pitch 2 (preferred). Pitch 2 holds one 9v9, so Rooks go on the
        // 3G at 09:30 rather than waiting for Pitch 2 at 11:00.
        Assert.Equal("Pitch 2 09:30", Slot(result, first));
        Assert.Equal("Large 3G 09:30", Slot(result, second));
    }

    [Fact]
    public void The_stadium_is_never_allocated()
    {
        var men = Home(Team("Men A", AgeGroup.Adult));

        var result = Allocate([men]);

        Assert.Empty(result.Allocated);
        Assert.Equal("No pitch set up for Adult", Assert.Single(result.NotAllocated).Reason);
    }

    [Fact]
    public void The_team_late_last_week_is_not_last_this_week()
    {
        var ants = Team("Ants", AgeGroup.U9);
        var bees = Team("Bees", AgeGroup.U9);
        var cats = Team("Cats", AgeGroup.U9);
        var lastWeek = Sun.AddDays(-7);
        FixtureDto Confirmed(TeamSummaryDto team, TimeOnly start) => Home(team, lastWeek,
            new FixtureAllocationDto { PitchId = Large3G.PitchId, Start = start, Duration = TimeSpan.FromMinutes(90), IsConfirmed = true });
        // Last week: Ants and Bees at 09:30, Cats last at 11:00.
        var history = new[] { Confirmed(ants, new(9, 30)), Confirmed(bees, new(9, 30)), Confirmed(cats, new(11, 0)) };
        var fixtures = new[] { Home(cats), Home(ants), Home(bees) };

        var result = Allocate(fixtures, history);

        // The 3G holds two 7v7s at once. Cats (late last week) go first; Ants and Bees have never been late, so one of
        // them goes last – Bees, as ties are settled by name so the answer never changes.
        Assert.Equal("Large 3G 09:30", Slot(result, fixtures[0]));
        Assert.Equal("Large 3G 09:30", Slot(result, fixtures[1]));
        Assert.Equal("Large 3G 11:00", Slot(result, fixtures[2]));
    }

    // Sunset in Thame on Sunday 6 December 2026 is about 15:55.
    private static AllocationSettings U11sOnPitch2(bool floodlit = false, int marginMinutes = 0) => Settings with
    {
        Pitches = [Large3G, Pitch2 with { Floodlit = floodlit }, Stadium],
        AgeGroups = [new() { AgeGroup = AgeGroup.U11, Pitches = [Pitch2.PitchId] }],
        SunsetMargin = TimeSpan.FromMinutes(marginMinutes),
    };

    private static List<FixtureDto> U11s(int count) =>
        [.. Enumerable.Range(1, count).Select(i => Home(Team($"U11 {i}", AgeGroup.U11)))];

    [Fact]
    public void Without_floodlights_the_last_game_must_finish_by_sunset()
    {
        var fixtures = U11s(5);

        var result = Allocate(fixtures, settings: U11sOnPitch2());

        // 09:30, 11:00, 12:30, 14:00 (ends 15:30); a fifth would end at 17:00, after sunset.
        Assert.Equal(["09:30", "11:00", "12:30", "14:00"], result.Allocated.Select(a => a.Start.ToString("HH:mm")));
        Assert.Equal("No space on Pitch 2", Assert.Single(result.NotAllocated).Reason);
    }

    [Fact]
    public void A_floodlit_pitch_has_no_sunset_limit_and_the_margin_brings_the_limit_forward()
    {
        Assert.Equal(5, Allocate(U11s(5), settings: U11sOnPitch2(floodlit: true)).Allocated.Count);
        Assert.Equal(3, Allocate(U11s(5), settings: U11sOnPitch2(marginMinutes: 30)).Allocated.Count);   // by 15:25
    }

    [Fact]
    public void A_leagues_kick_off_window_limits_when_its_games_start()
    {
        var girls = Enumerable.Range(1, 3).Select(i => Home(Team($"Girls {i}", AgeGroup.U9, League.OxGirls))).ToList();
        var settings = Settings with
        {
            Leagues = [new() { League = League.OxGirls, EarliestKickOff = new(10, 0), LatestKickOff = new(10, 30) }],
        };

        var result = Allocate(girls, settings: settings);

        // The 3G holds two 7v7s: both at 10:00 (not 09:30); the third would kick off at 11:30, after 10:30.
        Assert.Equal(["10:00", "10:00"], result.Allocated.Select(a => a.Start.ToString("HH:mm")));
        Assert.Equal("No space on Large 3G between 10:00 and 10:30", Assert.Single(result.NotAllocated).Reason);
    }

    [Fact]
    public void The_same_earliest_and_latest_kick_off_is_a_fixed_kick_off_placed_before_the_others()
    {
        var fixedTime = Home(Team("Over 50s", AgeGroup.U11, League.OxOver50));
        var others = U11s(2);
        var settings = Settings with
        {
            AgeGroups = [new() { AgeGroup = AgeGroup.U11, Pitches = [Pitch2.PitchId] }],
            Leagues = [new() { League = League.OxOver50, EarliestKickOff = new(11, 0), LatestKickOff = new(11, 0) }],
        };

        var result = Allocate([.. others, fixedTime], settings: settings);

        // Over 50s get 11:00 first; the others fill round it: 09:30, then 12:30 (11:00 is taken).
        Assert.Equal("Pitch 2 11:00", Slot(result, fixedTime));
        Assert.Equal(["Pitch 2 09:30", "Pitch 2 12:30"], others.Select(f => Slot(result, f)).Order());
    }

    [Fact]
    public void U7s_play_3v3_by_default_and_share_a_pitch_set_up_for_it()
    {
        var g3 = Large3G with { GamesAtOnce = new Dictionary<TeamSize, int>(Large3G.GamesAtOnce) { [TeamSize._3v3] = 8 } };
        var settings = Settings with
        {
            Pitches = [g3, Pitch2, Stadium],
            AgeGroups = [new() { AgeGroup = AgeGroup.U7, Pitches = [g3.PitchId] }],
        };
        var u7s = Enumerable.Range(1, 9).Select(i => Home(Team($"U7 {i}", AgeGroup.U7))).ToList();

        var result = Allocate(u7s, settings: settings);

        // Eight 3v3 games fit on the 3G at once; the ninth waits.
        Assert.Equal(8, result.Allocated.Count(a => a.Start == new TimeOnly(9, 30)));
        Assert.Equal(1, result.Allocated.Count(a => a.Start == new TimeOnly(11, 0)));
        Assert.Equal(TeamSize._3v3, TeamRules.TeamSize(AgeGroup.U7));
    }

    [Fact]
    public void A_pitch_not_set_up_for_3v3_says_so()
    {
        var settings = Settings with { AgeGroups = [new() { AgeGroup = AgeGroup.U7, Pitches = [Pitch2.PitchId] }] };

        var result = Allocate([Home(Team("Minis", AgeGroup.U7))], settings: settings);

        Assert.Equal("Pitch 2 can't take 3v3 games", Assert.Single(result.NotAllocated).Reason);
    }

    private static BookingDto Booking(PitchRule pitch, DateTime start, DateTime end, bool recurring) =>
        new() { Title = "Booked", PitchId = pitch.PitchId, PitchName = pitch.Name, Start = start, End = end, IsRecurring = recurring };

    [Fact]
    public void A_recurring_booking_that_has_ended_does_not_block_the_pitch()
    {
        // As in the real data: Saturdays 09:00-10:00 from January to May 2022 – not one block from January to May.
        var settings = Settings with { AgeGroups = [new() { AgeGroup = AgeGroup.U11, Pitches = [Pitch2.PitchId] }] };
        var old = Booking(Pitch2, new(2022, 1, 29, 9, 0, 0), new(2022, 5, 28, 10, 0, 0), recurring: true);
        var owls = Home(Team("Owls", AgeGroup.U11));

        var result = PitchAllocator.Allocate(new AllocationInput { Fixtures = [owls], Bookings = [old], Settings = settings });

        Assert.Equal("Pitch 2 09:30", Slot(result, owls));
    }

    [Fact]
    public void A_recurring_booking_blocks_only_its_weekday_and_times_between_its_dates()
    {
        // Sundays 09:00-10:00 this season.
        var sundays = Booking(Pitch2, new(2026, 9, 6, 9, 0, 0), new(2027, 5, 30, 10, 0, 0), recurring: true);

        Assert.Equal((Pitch2.PitchId, TimeSpan.FromHours(9), TimeSpan.FromHours(10)), PitchAllocator.BookingOn(Sun, sundays));
        Assert.Null(PitchAllocator.BookingOn(Sun.AddDays(-1), sundays));                  // Saturday
        Assert.Null(PitchAllocator.BookingOn(new DateOnly(2027, 6, 6), sundays));          // after its last date
        Assert.Null(PitchAllocator.BookingOn(new DateOnly(2026, 8, 30), sundays));         // before its first

        var settings = Settings with { AgeGroups = [new() { AgeGroup = AgeGroup.U11, Pitches = [Pitch2.PitchId] }] };
        var owls = Home(Team("Owls", AgeGroup.U11));
        var result = PitchAllocator.Allocate(new AllocationInput { Fixtures = [owls], Bookings = [sundays], Settings = settings });
        Assert.Equal("Pitch 2 10:00", Slot(result, owls));                                 // after the booking
    }

    [Fact]
    public void A_one_off_booking_over_several_days_blocks_each_of_them()
    {
        var festival = Booking(Pitch2, new(2026, 12, 5, 9, 0, 0), new(2026, 12, 6, 18, 0, 0), recurring: false);

        Assert.Equal((Pitch2.PitchId, TimeSpan.Zero, TimeSpan.FromHours(18)), PitchAllocator.BookingOn(Sun, festival));
        Assert.Equal((Pitch2.PitchId, TimeSpan.FromHours(9), TimeSpan.FromDays(1)), PitchAllocator.BookingOn(Sun.AddDays(-1), festival));
        Assert.Null(PitchAllocator.BookingOn(Sun.AddDays(1), festival));
    }

    [Fact]
    public void A_younger_team_never_plays_after_an_older_one_on_the_same_pitch()
    {
        // The 3G holds four 5v5s. Starting both U8s first would finish at 11:30, but youngest first is the rule:
        // three U6s and one U8 at 09:30, the other U8 when a U6 finishes (10:30) – finishing at 12:15.
        var g3 = Large3G with { GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._5v5] = 4 } };
        var settings = new AllocationSettings
        {
            Pitches = [g3],
            AgeGroups =
            [
                new() { AgeGroup = AgeGroup.U6, Pitches = [g3.PitchId], Duration = TimeSpan.FromMinutes(60) },
                new() { AgeGroup = AgeGroup.U8, Pitches = [g3.PitchId], Duration = TimeSpan.FromMinutes(105) },
            ],
        };
        var u6s = Enumerable.Range(1, 3).Select(i => Home(Team($"U6 {i}", AgeGroup.U6))).ToList();
        var u8s = Enumerable.Range(1, 2).Select(i => Home(Team($"U8 {i}", AgeGroup.U8))).ToList();

        var result = Allocate([.. u6s, .. u8s], settings: settings);

        Assert.All(u6s, f => Assert.Equal("Large 3G 09:30", Slot(result, f)));
        Assert.Equal(["Large 3G 09:30", "Large 3G 10:30"], u8s.Select(f => Slot(result, f)).Order());
    }

    [Fact]
    public void Two_9v9_games_from_different_age_groups_share_a_3G_that_holds_two()
    {
        // U12 and U13 both play 9v9; the 3G takes two at once, Pitch 3 one. Three games: the day finishes earliest
        // with two side by side on the 3G and the third on Pitch 3, all at 09:30.
        var g3 = Large3G with { GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._9v9] = 2, [TeamSize._11v11] = 1 } };
        var p3 = Pitch2 with { Name = "Pitch 3", GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._9v9] = 1 } };
        var settings = new AllocationSettings
        {
            Pitches = [g3, p3],
            AgeGroups =
            [
                new() { AgeGroup = AgeGroup.U12, Pitches = [p3.PitchId, g3.PitchId] },
                new() { AgeGroup = AgeGroup.U13, Pitches = [p3.PitchId, g3.PitchId], Format = new MatchFormat(TeamSize._9v9) },
            ],
        };
        var u12 = Home(Team("U12", AgeGroup.U12));
        var u13s = Enumerable.Range(1, 2).Select(i => Home(Team($"U13 {i}", AgeGroup.U13))).ToList();

        var result = Allocate([u12, .. u13s], settings: settings);

        Assert.Equal(3, result.Allocated.Count);
        Assert.All(result.Allocated, a => Assert.Equal(new TimeOnly(9, 30), a.Start));
        Assert.Equal(2, result.Allocated.Count(a => a.PitchName == "Large 3G"));
    }

    [Fact]
    public void When_it_makes_no_difference_to_the_finish_younger_teams_play_first_on_a_pitch()
    {
        // Pitch 2 holds one 9v9: a U11 and a U12 one after the other finish at 12:30 either way, so the U11 goes first.
        var settings = Settings with
        {
            AgeGroups =
            [
                new() { AgeGroup = AgeGroup.U11, Pitches = [Pitch2.PitchId] },
                new() { AgeGroup = AgeGroup.U12, Pitches = [Pitch2.PitchId] },
            ],
        };
        var u12 = Home(Team("Older", AgeGroup.U12));
        var u11 = Home(Team("Younger", AgeGroup.U11));

        var result = Allocate([u12, u11], settings: settings);

        Assert.Equal("Pitch 2 09:30", Slot(result, u11));
        Assert.Equal("Pitch 2 11:00", Slot(result, u12));
    }

    [Fact]
    public void The_same_input_always_gives_the_same_schedule()
    {
        var fixtures = Enumerable.Range(1, 12).Select(i => Home(Team($"T{i}", (AgeGroup)(i % 6 + 1)))).ToList();
        var settings = Settings with
        {
            AgeGroups = [.. Enum.GetValues<AgeGroup>().Select(a => new AgeGroupRule { AgeGroup = a, Pitches = [Large3G.PitchId, Pitch2.PitchId] })],
        };

        var first = Allocate(fixtures, settings: settings);
        var second = Allocate(fixtures, settings: settings);

        Assert.Equal(first.Allocated, second.Allocated);
    }

    [Fact]
    public void The_day_is_planned_for_the_earliest_kick_offs_not_the_earliest_finish()
    {
        // As on 17 Jan: Pitch 2 takes one 11v11; the 3G is booked until 12:30. U14 (90 min) and U15 (105 min) can use
        // either; the O50 only Pitch 2. U15 then O50 on Pitch 2 and the U14 on the 3G at 12:30 finishes earliest
        // (14:00), but U14 then O50 on Pitch 2 has the same last kick-off (12:30) with the O50 starting 15 minutes
        // earlier – so that's the plan, even though the day ends at 14:15.
        var p2 = Pitch2 with { GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._11v11] = 1 } };
        var g3 = Large3G with { GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._11v11] = 1 } };
        var settings = new AllocationSettings
        {
            Pitches = [g3, p2],
            AgeGroups =
            [
                new() { AgeGroup = AgeGroup.U14, Pitches = [p2.PitchId, g3.PitchId], Duration = TimeSpan.FromMinutes(90) },
                new() { AgeGroup = AgeGroup.U15, Pitches = [p2.PitchId, g3.PitchId], Duration = TimeSpan.FromMinutes(105) },
                new() { AgeGroup = AgeGroup.O50, Pitches = [p2.PitchId], Duration = TimeSpan.FromMinutes(105) },
            ],
        };
        var u14 = Home(Team("U14", AgeGroup.U14));
        var u15 = Home(Team("U15", AgeGroup.U15));
        var o50 = Home(Team("Over 50s", AgeGroup.O50));
        var morning = Booking(g3, Sun.ToDateTime(new TimeOnly(9, 0)), Sun.ToDateTime(new TimeOnly(12, 30)), recurring: false);

        var result = PitchAllocator.Allocate(new AllocationInput { Fixtures = [u14, u15, o50], Bookings = [morning], Settings = settings });

        Assert.Equal("Pitch 2 09:30", Slot(result, u14));
        Assert.Equal("Pitch 2 11:00", Slot(result, o50));
        Assert.Equal("Large 3G 12:30", Slot(result, u15));
    }
}
