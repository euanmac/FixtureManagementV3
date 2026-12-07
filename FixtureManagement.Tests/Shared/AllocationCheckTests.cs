using FixtureManagement.Shared.Allocation;

namespace FixtureManagement.Tests.Shared;

/// <summary>PitchAllocator.Check: problems with allocations already made (by hand, or before the settings changed).</summary>
public class AllocationCheckTests
{
    private static readonly DateOnly Sun = new(2027, 1, 10);   // sunset at the club ≈ 16:13

    private static readonly PitchRule Grass = new()
    {
        PitchId = Guid.NewGuid(), Name = "Pitch 3", GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._9v9] = 1 },
    };
    private static readonly PitchRule G3 = new()
    {
        PitchId = Guid.NewGuid(), Name = "Large 3G", Floodlit = true,
        GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._9v9] = 2, [TeamSize._11v11] = 1 },
    };

    private static readonly AllocationSettings Settings = new()
    {
        Pitches = [Grass, G3],
        AgeGroups = [new() { AgeGroup = AgeGroup.U12, Pitches = [Grass.PitchId, G3.PitchId] }],
        Leagues = [new() { League = League.OxGirls, EarliestKickOff = new TimeOnly(10, 0), LatestKickOff = new TimeOnly(12, 0) }],
    };

    private static FixtureDto Game(string name, PitchRule pitch, int hour, int minute = 0, AgeGroup age = AgeGroup.U12,
        League league = League.SouthBucksMini, int minutes = 90)
    {
        var team = new TeamSummaryDto { Id = Guid.NewGuid(), Name = name, AgeGroup = age, League = league };
        return new FixtureDto
        {
            Id = Guid.NewGuid(), TeamId = team.Id, Team = team, Date = Sun, IsHome = true, Opponent = "Rivals", FixtureType = FixtureType.League,
            Allocation = new FixtureAllocationDto
            {
                Id = Guid.NewGuid(), PitchId = pitch.PitchId, PitchName = pitch.Name, Start = new TimeOnly(hour, minute),
                Duration = TimeSpan.FromMinutes(minutes), IsConfirmed = true,
            },
        };
    }

    private static List<string> Problems(IReadOnlyList<FixtureDto> fixtures, FixtureDto of, IReadOnlyList<BookingDto>? bookings = null) =>
        [.. PitchAllocator.Check(new AllocationInput { Fixtures = fixtures, Bookings = bookings ?? [], Settings = Settings })
            .Where(p => p.FixtureId == of.Id).Select(p => p.Problem)];

    [Fact]
    public void Allocations_that_follow_the_rules_have_no_problems()
    {
        // Two 9v9s side by side on the 3G (it holds two), one on Pitch 3, one after it.
        List<FixtureDto> games = [Game("A", G3, 9, 30), Game("B", G3, 9, 30), Game("C", Grass, 9, 30), Game("D", Grass, 11)];

        Assert.Empty(PitchAllocator.Check(new AllocationInput { Fixtures = games, Settings = Settings }));
    }

    [Fact]
    public void Two_games_on_a_pitch_that_holds_one_clash()
    {
        var first = Game("Lions", Grass, 9, 30);
        var second = Game("Tigers", Grass, 10, 30);

        Assert.Equal(["Clashes on Pitch 3 with U12 Boys - Lions 09:30–11:00"], Problems([first, second], second));
        Assert.Equal(["Clashes on Pitch 3 with U12 Boys - Tigers 10:30–12:00"], Problems([first, second], first));
    }

    [Fact]
    public void A_game_over_a_booking_clashes_with_it()
    {
        var game = Game("Lions", Grass, 9, 30);
        var booking = new BookingDto
        {
            Title = "Training", PitchId = Grass.PitchId, PitchName = Grass.Name,
            Start = Sun.ToDateTime(new TimeOnly(10, 0)), End = Sun.ToDateTime(new TimeOnly(11, 0)),
        };

        Assert.Equal(["Clashes on Pitch 3 with booking \"Training\" 10:00–11:00"], Problems([game], game, [booking]));
    }

    [Fact]
    public void A_pitch_the_age_group_does_not_use_or_that_cannot_take_the_size_is_a_problem()
    {
        var settings = Settings with { AgeGroups = [new() { AgeGroup = AgeGroup.U12, Pitches = [G3.PitchId] }] };
        var u12 = Game("Lions", Grass, 9, 30);
        var u15 = Game("Seniors", Grass, 12, age: AgeGroup.U15);   // 11v11

        var problems = PitchAllocator.Check(new AllocationInput { Fixtures = [u12, u15], Settings = settings });

        Assert.Equal(["Pitch 3 isn't one of its pitches (Large 3G)"], problems.Where(p => p.FixtureId == u12.Id).Select(p => p.Problem));
        Assert.Equal(["Pitch 3 isn't set up for 11v11 games"], problems.Where(p => p.FixtureId == u15.Id).Select(p => p.Problem));
    }

    [Fact]
    public void A_game_on_an_unlit_pitch_finishing_after_sunset_is_a_problem_but_not_on_a_floodlit_one()
    {
        var unlit = Game("Lions", Grass, 15, 0);   // 15:00–16:30
        var lit = Game("Tigers", G3, 15, 0);

        var problem = Assert.Single(Problems([unlit, lit], unlit));
        Assert.StartsWith("Finishes 16:30, after sunset (16:1", problem);
        Assert.EndsWith("– Pitch 3 has no floodlights", problem);
        Assert.Empty(Problems([unlit, lit], lit));
    }

    [Fact]
    public void A_kick_off_outside_the_league_times_is_a_problem()
    {
        var early = Game("Early", Grass, 9, 30, league: League.OxGirls);
        var late = Game("Late", G3, 12, 30, league: League.OxGirls);

        Assert.Equal(["Kicks off 09:30 – before the league's earliest (10:00)"], Problems([early, late], early));
        Assert.Equal(["Kicks off 12:30 – after the league's latest (12:00)"], Problems([early, late], late));
    }
}
