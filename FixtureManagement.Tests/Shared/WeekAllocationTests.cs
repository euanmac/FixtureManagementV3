using FixtureManagement.Shared.Allocation;
using NSubstitute;

namespace FixtureManagement.Tests.Shared;

public class WeekAllocationTests
{
    private static readonly DateOnly Monday = new(2026, 12, 7);
    private static readonly DateOnly Sunday = new(2026, 12, 13);
    private static readonly PitchRule Pitch2 = new()
    {
        PitchId = Guid.NewGuid(), Name = "Pitch 2", GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._9v9] = 1 },
    };

    private readonly IFixtureService fixtures = Substitute.For<IFixtureService>();
    private readonly IBookingService bookings = Substitute.For<IBookingService>();
    private readonly IAllocationSettingsService settings = Substitute.For<IAllocationSettingsService>();
    private readonly WeekAllocation allocation;

    public WeekAllocationTests()
    {
        allocation = new WeekAllocation(fixtures, bookings, settings);
        bookings.GetBookingsAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<BookingDto>());
        settings.GetSettingsAsync(Arg.Any<CancellationToken>()).Returns(new AllocationSettings
        {
            Pitches = [Pitch2],
            AgeGroups = [new() { AgeGroup = AgeGroup.U11, Pitches = [Pitch2.PitchId] }],
            Teams = [],
        });
        fixtures.SetAllocationAsync(Arg.Any<Guid>(), Arg.Any<FixtureAllocationDto>(), Arg.Any<CancellationToken>())
            .Returns(call => ServiceResult<FixtureAllocationDto>.Success(call.Arg<FixtureAllocationDto>()));
    }

    private static FixtureDto Home(string name, AgeGroup ageGroup = AgeGroup.U11, FixtureAllocationDto? allocation = null)
    {
        var team = new TeamSummaryDto { Id = Guid.NewGuid(), Name = name, AgeGroup = ageGroup, League = League.SouthBucksMini };
        return new FixtureDto
        {
            Id = Guid.NewGuid(), TeamId = team.Id, Team = team, Date = Sunday, IsHome = true, Opponent = "Rivals",
            FixtureType = FixtureType.League, Allocation = allocation,
        };
    }

    private void WeekHas(params FixtureDto[] week) =>
        fixtures.GetFixturesAsync(Arg.Is<FixtureQuery?>(q => q!.From == Monday && q.To == Sunday), Arg.Any<CancellationToken>()).Returns(week);

    [Fact]
    public async Task Allocate_saves_each_suggestion_unconfirmed_and_reports_what_could_not_be_placed()
    {
        var owls = Home("Owls");
        var rooks = Home("Rooks");
        var ants = Home("Ants", AgeGroup.U7);                     // no pitch set up for U7
        WeekHas(owls, rooks, ants);

        var result = await allocation.AllocateAsync(Monday, Sunday);

        Assert.Equal(2, result.Allocated.Count);
        Assert.Equal(("Ants", "No pitch set up for U7"), (result.NotAllocated.Single().Fixture.Team.Name, result.NotAllocated[0].Reason));
        await fixtures.Received(1).SetAllocationAsync(owls.Id,
            Arg.Is<FixtureAllocationDto>(a => a.PitchId == Pitch2.PitchId && !a.IsConfirmed && a.Duration == TimeSpan.FromMinutes(90)), Arg.Any<CancellationToken>());
        await fixtures.Received(1).SetAllocationAsync(rooks.Id, Arg.Any<FixtureAllocationDto>(), Arg.Any<CancellationToken>());
        // The season so far (1 August to the day before the week) is read for the kick-off rotation.
        await fixtures.Received(1).GetFixturesAsync(Arg.Is<FixtureQuery?>(q => q!.From == new DateOnly(2026, 8, 1) && q.To == Monday.AddDays(-1)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Clear_removes_only_the_weeks_unconfirmed_allocations()
    {
        FixtureAllocationDto At(bool confirmed) => new() { PitchId = Pitch2.PitchId, Start = new(10, 0), Duration = TimeSpan.FromMinutes(90), IsConfirmed = confirmed };
        var unconfirmed = Home("Owls", allocation: At(false));
        var confirmed = Home("Rooks", allocation: At(true));
        var none = Home("Bats");
        WeekHas(unconfirmed, confirmed, none);
        fixtures.RemoveAllocationAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);

        Assert.Equal(1, await allocation.ClearUnconfirmedAsync(Monday, Sunday));

        await fixtures.Received(1).RemoveAllocationAsync(unconfirmed.Id, Arg.Any<CancellationToken>());
        await fixtures.DidNotReceive().RemoveAllocationAsync(confirmed.Id, Arg.Any<CancellationToken>());
        await fixtures.DidNotReceive().RemoveAllocationAsync(none.Id, Arg.Any<CancellationToken>());
    }
}
