using FixtureManagement.Shared.Dtos;
using FixtureManagement.Shared.Services;

namespace FixtureManagement.Shared.Allocation;

/// <summary>What "Allocate this week" did.</summary>
public record WeekAllocationResult(
    IReadOnlyList<(FixtureDto Fixture, ProposedAllocation Allocation)> Allocated,
    IReadOnlyList<(FixtureDto Fixture, string Reason)> NotAllocated,
    IReadOnlyList<FixtureDto> Skipped);

/// <summary>The week checked without changing or allocating anything: problems with allocations already made, and home
/// fixtures without a pitch left to allocate by hand (auto-allocate off).</summary>
public record WeekAllocationCheck(
    IReadOnlyDictionary<Guid, IReadOnlyList<string>> Problems,
    IReadOnlySet<Guid> ByHand);

/// <summary>
/// Gameweek's "Allocate this week" and "Clear allocations", over the service interfaces so the website and the app
/// do the same. Always the whole week (not Gameweek's filters): allocating part of a day would leave odd gaps.
/// </summary>
public sealed class WeekAllocation(IFixtureService fixtures, IBookingService bookings, IAllocationSettingsService settings)
{
    /// <summary>
    /// Allocates every allocatable home fixture from <paramref name="from"/> to <paramref name="to"/> that has no
    /// allocation, and saves the allocations unconfirmed. Existing allocations stay and take up room, so running it
    /// again only fills gaps. Kick-off rotation uses this season's confirmed allocations before the week.
    /// </summary>
    public async Task<WeekAllocationResult> AllocateAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var input = await InputAsync(from, to, cancellationToken);
        var week = input.Fixtures;
        var result = PitchAllocator.Allocate(input);

        var byId = week.ToDictionary(f => f.Id);
        var allocated = new List<(FixtureDto, ProposedAllocation)>();
        var notAllocated = result.NotAllocated.Select(n => (byId[n.FixtureId], n.Reason)).ToList();
        foreach (var proposal in result.Allocated)
        {
            var saved = await fixtures.SetAllocationAsync(proposal.FixtureId, new FixtureAllocationDto
            {
                PitchId = proposal.PitchId, Start = proposal.Start, Duration = proposal.Duration, IsConfirmed = false,
            }, cancellationToken);
            if (saved.Succeeded)
                allocated.Add((byId[proposal.FixtureId], proposal));
            else
                notAllocated.Add((byId[proposal.FixtureId], $"Couldn't save {proposal.PitchName} {proposal.Start:HH:mm}"));
        }
        return new WeekAllocationResult(allocated, notAllocated, [.. result.Skipped.Select(id => byId[id])]);
    }

    /// <summary>
    /// Checks the allocations already made against the rules (<see cref="PitchAllocator.Check"/>) and lists the
    /// fixtures to allocate by hand. Allocates nothing and saves nothing – cheap enough for every page load.
    /// </summary>
    public async Task<WeekAllocationCheck> CheckAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        // No season history: that's only for rotating the late kick-off when allocating.
        var input = await InputAsync(from, to, cancellationToken, withHistory: false);
        return new WeekAllocationCheck(
            PitchAllocator.Check(input).GroupBy(p => p.FixtureId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(p => p.Problem)]),
            PitchAllocator.ByHand(input).ToHashSet());
    }

    private async Task<AllocationInput> InputAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken, bool withHistory = true)
    {
        var week = await fixtures.GetFixturesAsync(new FixtureQuery { From = from, To = to }, cancellationToken);
        var seasonStart = AllocationRotation.SeasonStart(from);
        var history = withHistory && from > seasonStart
            ? await fixtures.GetFixturesAsync(new FixtureQuery { From = seasonStart, To = from.AddDays(-1) }, cancellationToken)
            : [];
        return new AllocationInput
        {
            Fixtures = week,
            Bookings = await bookings.GetBookingsAsync(cancellationToken),
            History = history,
            Settings = await settings.GetSettingsAsync(cancellationToken),
        };
    }

    /// <summary>The week's unconfirmed allocations – what "Clear allocations" removes.</summary>
    public async Task<IReadOnlyList<FixtureDto>> UnconfirmedAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default) =>
        [.. (await fixtures.GetFixturesAsync(new FixtureQuery { From = from, To = to }, cancellationToken))
            .Where(f => f.Allocation is not null && !f.Allocation.IsConfirmed)];

    /// <summary>Removes the week's unconfirmed allocations (confirmed ones stay). Returns how many went.</summary>
    public async Task<int> ClearUnconfirmedAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var removed = 0;
        foreach (var fixture in await UnconfirmedAsync(from, to, cancellationToken))
            if (await fixtures.RemoveAllocationAsync(fixture.Id, cancellationToken))
                removed++;
        return removed;
    }
}
