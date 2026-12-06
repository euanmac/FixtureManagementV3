using FixtureManagement.Shared.Dtos;

namespace FixtureManagement.Shared.Allocation;

/// <summary>
/// Who has had the late kick-offs, so the allocator can share them out. A team was "late" on a day when its age group
/// had two or more home games and its kick-off was the latest of them (any pitch). Saturdays and Sundays are counted
/// separately; only this season's confirmed allocations count.
/// </summary>
public static class AllocationRotation
{
    public record LateSlots(int Count, DateOnly? Last)
    {
        public static readonly LateSlots None = new(0, null);
    }

    /// <summary>Seasons start on 1 August.</summary>
    public static DateOnly SeasonStart(DateOnly day) => new(day.Month >= 8 ? day.Year : day.Year - 1, 8, 1);

    /// <summary>Late kick-offs per team on the same day of the week as <paramref name="day"/>, this season, before it.</summary>
    public static IReadOnlyDictionary<Guid, LateSlots> Count(IEnumerable<FixtureDto> history, DateOnly day)
    {
        var seasonStart = SeasonStart(day);
        return history
            .Where(f => f.Date >= seasonStart && f.Date < day && f.Date.DayOfWeek == day.DayOfWeek
                        && f.Allocation is not null && f.Allocation.IsConfirmed)
            .GroupBy(f => (f.Date, f.Team.AgeGroup))
            .Where(games => games.Count() >= 2)
            .SelectMany(games => LatestOf(games.ToList()))
            .GroupBy(f => f.TeamId)
            .ToDictionary(late => late.Key, late => new LateSlots(late.Count(), late.Max(f => f.Date)));
    }

    private static IEnumerable<FixtureDto> LatestOf(IReadOnlyList<FixtureDto> games)
    {
        var latest = games.Max(f => f.Allocation!.Start);
        return games.Where(f => f.Allocation!.Start == latest);
    }
}
