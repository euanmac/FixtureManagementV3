using Bunit;
using FixtureManagement.Shared.Reconciliation;
using FixtureManagement.UI.Pages.Fixtures;
using NSubstitute;

namespace FixtureManagement.Tests.UI;

/// <summary>/gameweek: the week compared with the latest FullTime upload (the live-FullTime copy is GameweekLive).</summary>
public class GameweekPageInteractiveTests : InteractivePageTestBase
{
    private static readonly DateOnly Monday = new(2026, 12, 7);
    private static readonly DateOnly Sunday = new(2026, 12, 13);
    private readonly TeamDto lions = new() { Id = Guid.NewGuid(), Name = "Lions", AgeGroup = AgeGroup.U13, League = League.WycAndSouthBucksMinor, FullTimeLeagueId = "1", FullTimeTeamId = "2" };
    private readonly FixtureDto same;
    private readonly FixtureDto dropped;
    private readonly FixtureDto movedIn;
    private readonly FixtureDto droppedAllocated;

    public GameweekPageInteractiveTests()
    {
        same = new() { Id = Guid.NewGuid(), TeamId = lions.Id, Date = Sunday, Opponent = "Same FC", IsHome = true, FixtureType = FixtureType.League };
        dropped = new() { Id = Guid.NewGuid(), TeamId = lions.Id, Date = Sunday, Opponent = "Dropped FC", IsHome = false, FixtureType = FixtureType.League };
        movedIn = new() { Id = Guid.NewGuid(), TeamId = lions.Id, Date = Sunday.AddDays(-7), Opponent = "Moved FC", IsHome = true, FixtureType = FixtureType.League };
        droppedAllocated = new()
        {
            Id = Guid.NewGuid(), TeamId = lions.Id, Date = Sunday, Opponent = "Booked FC", IsHome = true, FixtureType = FixtureType.League,
            Allocation = new FixtureAllocationDto { Id = Guid.NewGuid(), PitchId = Guid.NewGuid(), PitchName = "Main", Start = new TimeOnly(10, 0), Duration = TimeSpan.FromHours(1) },
        };

        Teams.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns([lions]);
        Fixtures.GetFixturesAsync(Arg.Any<FixtureQuery?>(), Arg.Any<CancellationToken>()).Returns([same, dropped, droppedAllocated]);
        Fixtures.CreateFixturesAsync(Arg.Any<IReadOnlyList<FixtureDto>>(), Arg.Any<CancellationToken>())
            .Returns(ServiceResult<IReadOnlyList<FixtureDto>>.Success([]));
        Reconciliation.GetWeekAsync("FullTime", Monday, Sunday, Arg.Any<CancellationToken>()).Returns(new ReconciliationWeekDto
        {
            Upload = new SourceUploadSummaryDto { Source = "FullTime", SourceName = "FullTime", UploadedBy = "me@example.com", UploadedAt = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc) },
            CoveredTeamIds = [lions.Id],
            CoveredFrom = new DateOnly(2026, 11, 20),
            Items =
            [
                new ReconciliationItem { Kind = DifferenceKind.Same, Team = lions, App = same, Source = Src("Same FC", true) },
                new ReconciliationItem { Kind = DifferenceKind.OnlyInApp, Team = lions, App = dropped },
                new ReconciliationItem { Kind = DifferenceKind.OnlyInApp, Team = lions, App = droppedAllocated },
                new ReconciliationItem { Kind = DifferenceKind.OnlyInSource, Team = lions, Source = Src("New FC", false, FixtureType.Cup) },
                new ReconciliationItem { Kind = DifferenceKind.DateMoved, Team = lions, App = movedIn, Source = Src("Moved FC", true) },
            ],
        });
        GoTo($"gameweek?matchday={Sunday:dd-MMM-yyyy}&view=list");
    }

    private SourceFixture Src(string opponent, bool home, FixtureType type = FixtureType.League) =>
        new() { TeamId = lions.Id, Date = Sunday, Opponent = opponent, IsHome = home, FixtureType = type };

    private async Task<IRenderedComponent<Gameweek>> RenderLoadedAsync()
    {
        var page = Render<Gameweek>();
        await page.WaitForStateAsync(() => !page.Find("button[value='Allocate']").HasAttribute("disabled"), TimeSpan.FromSeconds(5));
        return page;
    }

    [Fact]
    public async Task Compares_the_week_with_the_latest_upload_and_says_when_it_was()
    {
        var page = await RenderLoadedAsync();

        Assert.Contains("Compared with the FullTime / JPL fetch of", page.Markup);
        Assert.Contains("me@example.com", page.Markup);
        Assert.NotNull(page.Find("a[href='fixtures/review']"));
        Assert.Empty(FullTime.ReceivedCalls());                         // no live FullTime fetching
    }

    [Fact]
    public async Task A_fixture_that_moved_into_the_week_is_flagged_without_edit_links()
    {
        var page = await RenderLoadedAsync();

        var row = page.FindAll("tbody tr").Single(r => r.TextContent.Contains("Moved FC"));
        Assert.Contains("In Fixture Manager on Sun 06/12", row.TextContent);
        Assert.Contains("Differs from FullTime", row.QuerySelector("i.bi-exclamation-triangle")!.GetAttribute("title"));
        Assert.DoesNotContain(row.QuerySelectorAll("a"), a => (a.GetAttribute("href") ?? "").StartsWith("fixtures/edit"));
    }

    [Fact]
    public async Task A_fixture_not_on_FullTime_is_a_warning()
    {
        var page = await RenderLoadedAsync();

        var row = page.FindAll("tbody tr").Single(r => r.TextContent.Contains("Dropped FC"));
        Assert.Contains("Not on FullTime", row.TextContent);
        Assert.NotNull(row.QuerySelector("i.bi-exclamation-triangle.text-warning"));
    }

    [Fact]
    public async Task Download_adds_the_FullTime_only_fixture_from_the_upload()
    {
        var page = await RenderLoadedAsync();

        await page.Find("button[value='Download']").ClickAsync(new());

        await Fixtures.Received(1).CreateFixturesAsync(
            Arg.Is<IReadOnlyList<FixtureDto>>(list => list.Count == 1 && list[0].Opponent == "New FC" && list[0].TeamId == lions.Id
                                                      && !list[0].IsHome && list[0].FixtureType == FixtureType.Cup && list[0].Date == Sunday),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Delete_unmatched_counts_and_deletes_only_unallocated_fixtures_not_on_FullTime()
    {
        var page = await RenderLoadedAsync();
        Assert.Equal("Delete unmatched 1", page.Find("button[value='Delete']").TextContent.Trim());   // not the allocated one

        await page.Find("button[value='Delete']").ClickAsync(new());

        await Fixtures.Received(1).DeleteFixtureAsync(dropped.Id, Arg.Any<CancellationToken>());
        await Fixtures.DidNotReceive().DeleteFixtureAsync(droppedAllocated.Id, Arg.Any<CancellationToken>());   // has a pitch booked
        await Fixtures.DidNotReceive().DeleteFixtureAsync(same.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task With_no_upload_it_says_so_and_shows_Fixture_Managers_fixtures()
    {
        Reconciliation.GetWeekAsync("FullTime", Monday, Sunday, Arg.Any<CancellationToken>()).Returns(new ReconciliationWeekDto());

        var page = await RenderLoadedAsync();

        Assert.Contains("Nothing has been fetched from FullTime or the JPL yet", page.Markup);
        Assert.Contains("Same FC", page.Markup);
    }

    private static string Filter(IRenderedComponent<Gameweek> page, string label) =>
        string.Join(" | ", page.FindAll(".filter-label").Single(l => l.TextContent == label).ParentElement!
            .QuerySelectorAll("a").Select(a => System.Text.RegularExpressions.Regex.Replace(a.TextContent, @"\s+", " ").Trim()));

    private static List<string> Opponents(IRenderedComponent<Gameweek> page) =>
        [.. new[] { "Same FC", "Dropped FC", "Booked FC", "New FC", "Moved FC" }.Where(o => page.FindAll("tbody tr").Any(r => r.TextContent.Contains(o)))];

    [Fact]
    public async Task The_filters_count_fixtures_and_nothing_is_filtered_by_default()
    {
        var page = await RenderLoadedAsync();

        Assert.Equal("Home 3 | Away 2", Filter(page, "Venue"));
        Assert.Equal("Wycombe and South Bucks Minor League 5", Filter(page, "League"));
        Assert.Equal("Sun 5", Filter(page, "Day"));                              // only days with fixtures
        Assert.Equal("Not confirmed 1", Filter(page, "Allocation"));
        Assert.Equal(5, Opponents(page).Count);
        Assert.DoesNotContain(page.FindAll("a"), a => a.TextContent == "Show all");
    }

    [Fact]
    public async Task Home_shows_only_home_fixtures_and_the_bulk_buttons_act_on_those_only()
    {
        GoTo($"gameweek?matchday={Sunday:dd-MMM-yyyy}&view=list&venue=home");

        var page = await RenderLoadedAsync();

        Assert.Equal(["Same FC", "Booked FC", "Moved FC"], Opponents(page));
        Assert.Equal("Download 0", page.Find("button[value='Download']").TextContent.Trim());       // New FC is away
        Assert.Equal("Delete unmatched 0", page.Find("button[value='Delete']").TextContent.Trim()); // Dropped FC is away
        var home = page.FindAll("a").Single(a => a.TextContent.Contains("Home"));
        Assert.Equal("true", home.GetAttribute("aria-current"));
        Assert.DoesNotContain("venue=", home.GetAttribute("href"));                                // clicking it again clears it
        Assert.Contains(page.FindAll("a"), a => a.TextContent == "Show all" && !a.GetAttribute("href")!.Contains("venue="));
        // Moving to another week keeps the filter.
        Assert.Contains("venue=home", page.Find("a[aria-label='prevSat']").GetAttribute("href"));
    }

    [Fact]
    public async Task Not_confirmed_shows_unconfirmed_allocations_and_Confirm_confirms_just_those()
    {
        GoTo($"gameweek?matchday={Sunday:dd-MMM-yyyy}&view=list&alloc=unconfirmed");

        var page = await RenderLoadedAsync();

        Assert.Equal(["Booked FC"], Opponents(page));
        await page.Find("button[value='Confirm']").ClickAsync(new());

        await Fixtures.Received(1).ConfirmAllocationsAsync(
            Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.First() == droppedAllocated.Id), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_team_with_no_fixture_this_week_is_hidden_once_a_venue_day_or_allocation_filter_is_on()
    {
        var bears = new TeamDto { Id = Guid.NewGuid(), Name = "Bears", AgeGroup = AgeGroup.U14, League = League.WycAndSouthBucksMinor };
        Teams.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns([lions, bears]);

        var all = await RenderLoadedAsync();
        Assert.Contains(all.FindAll("tbody a"), a => a.GetAttribute("title") == bears.DisplayName);

        GoTo($"gameweek?matchday={Sunday:dd-MMM-yyyy}&view=list&day=Sunday");
        var sunday = await RenderLoadedAsync();
        Assert.DoesNotContain(sunday.FindAll("tbody a"), a => a.GetAttribute("title") == bears.DisplayName);
        Assert.Equal(5, Opponents(sunday).Count);
    }

    [Fact]
    public async Task A_FullTime_fixture_someone_chose_not_to_add_is_accepted_and_can_still_be_downloaded()
    {
        Reconciliation.GetWeekAsync("FullTime", Monday, Sunday, Arg.Any<CancellationToken>()).Returns(new ReconciliationWeekDto
        {
            Upload = new SourceUploadSummaryDto { Source = "FullTime", SourceName = "FullTime" },
            CoveredTeamIds = [lions.Id],
            CoveredFrom = new DateOnly(2026, 11, 20),
            Items = [new ReconciliationItem { Kind = DifferenceKind.OnlyInSource, Team = lions, Source = Src("Not Wanted FC", false), Kept = true, KeptBy = "me@example.com" }],
        });
        Fixtures.GetFixturesAsync(Arg.Any<FixtureQuery?>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<FixtureDto>());

        var page = await RenderLoadedAsync();

        var row = page.FindAll("tbody tr").Single(r => r.TextContent.Contains("Not Wanted FC"));
        Assert.Contains("Accepted", row.QuerySelector("i")!.GetAttribute("title"));
        Assert.NotNull(row.QuerySelector("button[name='RowAction'][value$='|UseSource']"));                    // per-row "add it"
        Assert.DoesNotContain(row.QuerySelectorAll("a"), a => (a.GetAttribute("href") ?? "").StartsWith("fixtures/edit"));
        Assert.Equal("Download 0", page.Find("button[value='Download']").TextContent.Trim());                 // bulk download respects the decision
    }

    [Fact]
    public async Task Allocate_this_week_saves_unconfirmed_allocations_and_says_what_it_did()
    {
        var main = new FixtureManagement.Shared.Allocation.PitchRule
        {
            PitchId = Guid.NewGuid(), Name = "Main",
            GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._9v9] = 1, [TeamSize._11v11] = 1 },
        };
        same.Team = new TeamSummaryDto { Id = lions.Id, Name = lions.Name, AgeGroup = lions.AgeGroup, League = lions.League };
        AllocationSettings.GetSettingsAsync(Arg.Any<CancellationToken>()).Returns(new FixtureManagement.Shared.Allocation.AllocationSettings
        {
            Pitches = [main],
            AgeGroups = [new() { AgeGroup = AgeGroup.U13, Pitches = [main.PitchId] }],
        });
        Fixtures.SetAllocationAsync(Arg.Any<Guid>(), Arg.Any<FixtureAllocationDto>(), Arg.Any<CancellationToken>())
            .Returns(call => ServiceResult<FixtureAllocationDto>.Success(call.Arg<FixtureAllocationDto>()));
        var page = await RenderLoadedAsync();

        await page.Find("button[value='Allocate']").ClickAsync(new());

        await Fixtures.Received(1).SetAllocationAsync(same.Id,
            Arg.Is<FixtureAllocationDto>(a => a.PitchId == main.PitchId && a.Start == new TimeOnly(9, 30) && !a.IsConfirmed), Arg.Any<CancellationToken>());
        await Fixtures.DidNotReceive().SetAllocationAsync(droppedAllocated.Id, Arg.Any<FixtureAllocationDto>(), Arg.Any<CancellationToken>());
        Assert.Contains("Allocated 1 fixture (unconfirmed)", page.Markup);
    }

    [Fact]
    public async Task Clear_allocations_asks_first_then_removes_the_weeks_unconfirmed_allocations()
    {
        Fixtures.RemoveAllocationAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        var page = await RenderLoadedAsync();
        Assert.Contains("Clear allocations 1", page.Find("button[value='Clear']").TextContent);

        await page.Find("button[value='Clear']").ClickAsync(new());

        Assert.Contains("Remove the 1 unconfirmed allocation this week?", page.Markup);
        await Fixtures.DidNotReceive().RemoveAllocationAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());

        await page.Find("button[value='ClearConfirmed']").ClickAsync(new());

        await Fixtures.Received(1).RemoveAllocationAsync(droppedAllocated.Id, Arg.Any<CancellationToken>());
        Assert.Contains("Removed 1 unconfirmed allocation.", page.Markup);
        Assert.DoesNotContain("Remove the 1 unconfirmed allocation this week?", page.Markup);
    }
}
