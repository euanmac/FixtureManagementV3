using FixtureManagement.Shared.Allocation;

namespace FixtureManagement.Tests.Shared;

public class AllocationSummaryTests
{
    private static readonly DateOnly Sat = new(2026, 12, 5);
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

    private readonly TeamSummaryDto ants = Team("Ants", AgeGroup.U6);
    private readonly TeamSummaryDto bats = Team("Bats", AgeGroup.U9);
    private readonly TeamSummaryDto owls = Team("Owls", AgeGroup.U11);
    private readonly TeamSummaryDto men = Team("Men A", AgeGroup.Adult);
    private readonly TeamSummaryDto handPicked = Team("Hand Picked", AgeGroup.U9);

    private AllocationSettings Settings => new()
    {
        Pitches = [Large3G, Pitch2],
        AgeGroups =
        [
            new() { AgeGroup = AgeGroup.U6, Pitches = [Large3G.PitchId] },
            new() { AgeGroup = AgeGroup.U9, Pitches = [Large3G.PitchId] },
            new() { AgeGroup = AgeGroup.U11, Pitches = [Pitch2.PitchId] },
        ],
        Teams = [new() { TeamId = handPicked.Id, AutoAllocate = false }],
    };

    private static TeamSummaryDto Team(string name, AgeGroup ageGroup) =>
        new() { Id = Guid.NewGuid(), Name = name, AgeGroup = ageGroup, League = League.SouthBucksMini };

    private static FixtureDto Home(TeamSummaryDto team, DateOnly date, FixtureAllocationDto? allocation = null) => new()
    {
        Id = Guid.NewGuid(), TeamId = team.Id, Team = team, Date = date, IsHome = true,
        Opponent = $"{team.Name} Rivals", FixtureType = FixtureType.League, Allocation = allocation,
    };

    private static FixtureAllocationDto Allocation(PitchRule pitch, TimeOnly start, bool confirmed) => new()
    {
        PitchId = pitch.PitchId, PitchName = pitch.Name, Start = start, Duration = TimeSpan.FromMinutes(90), IsConfirmed = confirmed,
    };

    private static string Describe(PitchEntry e) => $"{e.Start:HH:mm}-{e.End:HH:mm} {e.Source}";

    [Fact]
    public void Each_pitch_shows_manual_allocations_suggestions_and_bookings_in_time_order()
    {
        var batsGame = Home(bats, Sun, Allocation(Large3G, new(9, 30), confirmed: true));     // by hand, confirmed
        var owlsGame = Home(owls, Sun, Allocation(Pitch2, new(11, 0), confirmed: false));     // by hand, not confirmed
        var antsGame = Home(ants, Sun);                                                       // to allocate
        var input = new AllocationInput
        {
            Fixtures = [batsGame, owlsGame, antsGame],
            // Booked 14:00-16:00 on Sundays from November to May: repeats this week.
            Bookings = [new BookingDto { Title = "Walking football", PitchId = Large3G.PitchId, PitchName = Large3G.Name,
                Start = new DateTime(2026, 11, 1, 14, 0, 0), End = new DateTime(2027, 5, 30, 16, 0, 0), IsRecurring = true }],
            Settings = Settings,
        };

        var day = Assert.Single(AllocationSummary.Build(input, PitchAllocator.Allocate(input)));

        Assert.Equal(Sun, day.Date);
        Assert.Equal(["Large 3G", "Pitch 2"], day.Pitches.Select(p => p.PitchName));         // settings order
        var threeG = day.Pitches[0].Entries;
        // Same start: by title (Ants before Bats). The U6 5v5 shares the 3G with the U9 7v7.
        Assert.Equal(["09:30-11:00 Suggested", "09:30-11:00 Confirmed", "14:00-16:00 Booking"], threeG.Select(Describe));
        Assert.Equal(antsGame.Id, threeG[0].FixtureId);
        Assert.Contains("Bats Rivals", threeG[1].Title);
        Assert.Equal("Walking football", threeG[2].Title);
        Assert.Null(threeG[2].FixtureId);
        Assert.Equal(["11:00-12:30 Unconfirmed"], day.Pitches[1].Entries.Select(Describe));
        Assert.Empty(day.NotAllocated);
    }

    [Fact]
    public void Fixtures_without_a_pitch_are_listed_with_the_reason_and_skipped_teams_separately()
    {
        var menGame = Home(men, Sun);                       // no pitch set up for adults
        var skipped = Home(handPicked, Sun);                // auto-allocate off
        var input = new AllocationInput { Fixtures = [menGame, skipped], Settings = Settings };

        var day = Assert.Single(AllocationSummary.Build(input, PitchAllocator.Allocate(input)));

        Assert.Empty(day.Pitches);
        var notAllocated = Assert.Single(day.NotAllocated);
        Assert.Same(menGame, notAllocated.Fixture);
        Assert.Equal("No pitch set up for Adult", notAllocated.Reason);
        Assert.Same(skipped, Assert.Single(day.Skipped));
    }

    [Fact]
    public void Each_day_has_its_own_summary_and_without_a_run_it_shows_existing_allocations_only()
    {
        var input = new AllocationInput
        {
            Fixtures = [Home(owls, Sun, Allocation(Pitch2, new(9, 30), confirmed: true)), Home(ants, Sat)],
            Settings = Settings,
        };

        var days = AllocationSummary.Build(input, AllocationResult.Empty);

        Assert.Equal([Sat, Sun], days.Select(d => d.Date));
        Assert.Empty(days[0].Pitches);                     // Ants not allocated, and no run
        Assert.Equal("Pitch 2", Assert.Single(days[1].Pitches).PitchName);
    }
}
