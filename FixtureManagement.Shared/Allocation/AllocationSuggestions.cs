using FixtureManagement.Shared.Dtos;
using FixtureManagement.Shared.Models;

namespace FixtureManagement.Shared.Allocation;

/// <summary>
/// Starting values for the settings page, learnt from allocations already made (this season's): which pitches each
/// age group plays on, how long its games are, and how many games of a size a pitch has held at once. Pure.
/// </summary>
public static class AllocationSuggestions
{
    /// <summary>Per age group: its pitches, most used first (ties in pitch order), and its most common duration.</summary>
    public static IReadOnlyList<AgeGroupRule> AgeGroups(IEnumerable<FixtureDto> fixtures, IReadOnlyList<PitchRule> pitches)
    {
        var pitchOrder = pitches.Select((p, i) => (p.PitchId, i)).ToDictionary(p => p.PitchId, p => p.i);
        return Allocated(fixtures, pitchOrder.Keys.ToHashSet())
            .GroupBy(f => f.Team.AgeGroup)
            .OrderBy(g => g.Key)
            .Select(g => new AgeGroupRule
            {
                AgeGroup = g.Key,
                Pitches = [.. g.GroupBy(f => f.Allocation!.PitchId)
                    .OrderByDescending(p => p.Count()).ThenBy(p => pitchOrder[p.Key])
                    .Select(p => p.Key)],
                Duration = g.GroupBy(f => f.Allocation!.Duration)
                    .OrderByDescending(d => d.Count()).ThenByDescending(d => d.Key)
                    .First().Key,
            })
            .ToList();
    }

    /// <summary>Per pitch and match size: the most games of that size it has held at the same moment.</summary>
    public static IReadOnlyDictionary<Guid, IReadOnlyDictionary<TeamSize, int>> GamesAtOnce(IEnumerable<FixtureDto> fixtures,
        IReadOnlyList<PitchRule> pitches)
    {
        var allocated = Allocated(fixtures, pitches.Select(p => p.PitchId).ToHashSet()).ToList();
        return allocated
            .GroupBy(f => f.Allocation!.PitchId)
            .ToDictionary(
                pitch => pitch.Key,
                pitch => (IReadOnlyDictionary<TeamSize, int>)pitch
                    .GroupBy(f => TeamRules.TeamSize(f.Team.AgeGroup))
                    .ToDictionary(size => size.Key, size => MostAtOnce(size.ToList())));
    }

    /// <summary>The most games overlapping at once: some game's start is always one of the busiest moments.</summary>
    private static int MostAtOnce(IReadOnlyList<FixtureDto> games) =>
        games.Max(g => games.Count(o => o.Date == g.Date
                                        && o.Allocation!.Start <= g.Allocation!.Start
                                        && g.Allocation.Start.ToTimeSpan() < o.Allocation.Start.ToTimeSpan() + o.Allocation.Duration));

    private static IEnumerable<FixtureDto> Allocated(IEnumerable<FixtureDto> fixtures, IReadOnlySet<Guid> pitchIds) =>
        fixtures.Where(f => f.Allocation is not null && pitchIds.Contains(f.Allocation.PitchId) && f.Allocation.Duration > TimeSpan.Zero);
}
