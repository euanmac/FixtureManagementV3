using FixtureManagement.Shared.Allocation;

namespace FixtureManagement.Tests.Shared;

public class AllocationSuggestionsTests
{
    private static readonly PitchRule G3 = new() { PitchId = Guid.NewGuid(), Name = "Large 3G" };
    private static readonly PitchRule P2 = new() { PitchId = Guid.NewGuid(), Name = "Pitch 2" };
    private static readonly PitchRule[] Pitches = [G3, P2];
    private static readonly DateOnly Sat = new(2026, 11, 7);

    private static FixtureDto Allocated(AgeGroup ageGroup, PitchRule pitch, TimeOnly start, int minutes = 60, DateOnly? date = null)
    {
        var team = new TeamSummaryDto { Id = Guid.NewGuid(), Name = "T", AgeGroup = ageGroup };
        return new FixtureDto
        {
            Id = Guid.NewGuid(), TeamId = team.Id, Team = team, Date = date ?? Sat, IsHome = true, Opponent = "X",
            Allocation = new FixtureAllocationDto { PitchId = pitch.PitchId, Start = start, Duration = TimeSpan.FromMinutes(minutes) },
        };
    }

    [Fact]
    public void Each_age_group_gets_its_most_used_pitches_first_and_its_usual_game_length()
    {
        var fixtures = new[]
        {
            Allocated(AgeGroup.U9, P2, new(9, 30), 75),
            Allocated(AgeGroup.U9, G3, new(9, 30), 75, Sat.AddDays(7)),
            Allocated(AgeGroup.U9, P2, new(11, 0), 75, Sat.AddDays(14)),
            Allocated(AgeGroup.U9, P2, new(11, 0), 60, Sat.AddDays(21)),
            Allocated(AgeGroup.U7, G3, new(10, 0)),
            new FixtureDto { Team = new TeamSummaryDto { AgeGroup = AgeGroup.U12 } },   // not allocated: ignored
        };

        var rules = AllocationSuggestions.AgeGroups(fixtures, Pitches);

        Assert.Equal([AgeGroup.U7, AgeGroup.U9], rules.Select(r => r.AgeGroup));
        Assert.Equal([P2.PitchId, G3.PitchId], rules[1].Pitches);
        Assert.Equal(TimeSpan.FromMinutes(75), rules[1].Duration);
        Assert.Equal(TimeSpan.FromMinutes(60), rules[0].Duration);
    }

    [Fact]
    public void A_pitch_holds_the_most_games_of_a_size_seen_there_at_the_same_time()
    {
        var fixtures = new[]
        {
            Allocated(AgeGroup.U7, G3, new(9, 30)),                     // 5v5
            Allocated(AgeGroup.U7, G3, new(9, 30)),
            Allocated(AgeGroup.U7, G3, new(10, 0)),                     // overlaps both: 3 at 10:00
            Allocated(AgeGroup.U7, G3, new(10, 30)),                    // the 09:30s have finished: 2
            Allocated(AgeGroup.U9, G3, new(12, 0)),                     // 7v7
            Allocated(AgeGroup.U7, G3, new(9, 30), date: Sat.AddDays(7)),
        };

        var games = AllocationSuggestions.GamesAtOnce(fixtures, Pitches);

        Assert.Equal(3, games[G3.PitchId][TeamSize._5v5]);
        Assert.Equal(1, games[G3.PitchId][TeamSize._7v7]);
        Assert.False(games.ContainsKey(P2.PitchId));
    }
}
