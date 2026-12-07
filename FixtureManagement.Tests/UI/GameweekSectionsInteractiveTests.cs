using Bunit;
using FixtureManagement.Shared.Allocation;
using FixtureManagement.Shared.Reconciliation;
using FixtureManagement.UI.Pages.Fixtures;
using NSubstitute;

namespace FixtureManagement.Tests.UI;

/// <summary>/gameweek grouped view in the app (interactive): the same sections, no Schedule links (the app has no Schedule).</summary>
public class GameweekSectionsInteractiveTests : InteractivePageTestBase
{
    private static readonly DateOnly Monday = new(2026, 12, 7);
    private static readonly DateOnly Sunday = new(2026, 12, 13);
    private static readonly PitchRule Pitch2 = new()
    {
        PitchId = Guid.NewGuid(), Name = "Pitch 2", GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._9v9] = 1 },
    };
    private readonly TeamDto lions = new() { Id = Guid.NewGuid(), Name = "Lions", AgeGroup = AgeGroup.U12, League = League.WycAndSouthBucksMinor };

    private FixtureDto Fixture(string opponent, bool home, int? kickOffHour = null)
    {
        var team = new TeamSummaryDto { Id = lions.Id, Name = lions.Name, AgeGroup = lions.AgeGroup, League = lions.League };
        return new FixtureDto
        {
            Id = Guid.NewGuid(), TeamId = lions.Id, Team = team, Date = Sunday, IsHome = home, Opponent = opponent, FixtureType = FixtureType.League,
            Allocation = kickOffHour is null ? null : new FixtureAllocationDto
            {
                Id = Guid.NewGuid(), PitchId = Pitch2.PitchId, PitchName = Pitch2.Name, Start = new TimeOnly(kickOffHour.Value, 0),
                Duration = TimeSpan.FromMinutes(90), IsConfirmed = true,
            },
        };
    }

    [Fact]
    public async Task Fixtures_are_sorted_into_issues_ready_and_allocated()
    {
        var ready = Fixture("Ready Rovers", home: true);
        var fine = Fixture("Fine Town", home: true, kickOffHour: 9);
        var clash = Fixture("Clash City", home: true, kickOffHour: 10);   // overlaps Fine Town on a pitch that holds one
        var away = Fixture("Away Albion", home: false);
        var notOnFullTime = Fixture("Unknown United", home: false);
        Fixtures.GetFixturesAsync(Arg.Any<FixtureQuery?>(), Arg.Any<CancellationToken>()).Returns([ready, fine, clash, away, notOnFullTime]);
        Teams.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns([lions]);
        AllocationSettings.GetSettingsAsync(Arg.Any<CancellationToken>()).Returns(new AllocationSettings
        {
            Pitches = [Pitch2],
            AgeGroups = [new() { AgeGroup = AgeGroup.U12, Pitches = [Pitch2.PitchId] }],
        });
        ReconciliationItem Same(FixtureDto f) => new()
        {
            Kind = DifferenceKind.Same, Team = lions, App = f,
            Source = new SourceFixture { TeamId = lions.Id, Date = Sunday, Opponent = f.Opponent, IsHome = f.IsHome, FixtureType = f.FixtureType },
        };
        Reconciliation.GetWeekAsync("FullTime", Monday, Sunday, Arg.Any<CancellationToken>()).Returns(new ReconciliationWeekDto
        {
            Upload = new SourceUploadSummaryDto { Source = "FullTime", SourceName = "FullTime", UploadedBy = "me@example.com", UploadedAt = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc) },
            CoveredTeamIds = [lions.Id],
            CoveredFrom = new DateOnly(2026, 11, 20),
            Items = [Same(ready), Same(fine), Same(clash), Same(away), new ReconciliationItem { Kind = DifferenceKind.OnlyInApp, Team = lions, App = notOnFullTime }],
        });
        GoTo($"gameweek/sections?matchday={Sunday:dd-MMM-yyyy}");

        var page = Render<Gameweek>();
        await page.WaitForStateAsync(() => !page.Find("button[value='Allocate']").HasAttribute("disabled"), TimeSpan.FromSeconds(5));

        var issues = page.Find("#issues").TextContent;
        Assert.Contains("Clash City", issues);
        Assert.Contains("Clashes on Pitch 2 with", issues);
        Assert.Contains("Fine Town", issues);              // both sides of a clash
        Assert.Contains("Unknown United", issues);         // not on FullTime
        Assert.Contains("Ready Rovers", page.Find("#ready").TextContent);
        Assert.Contains("Away Albion", page.Find("#nopitch").TextContent);
        Assert.Contains("0", page.Find("#allocated summary").TextContent);   // Fine Town and Clash City are in Issues
        Assert.True(page.Find("#issues").HasAttribute("open"));
        Assert.False(page.Find("#allocated").HasAttribute("open"));
        Assert.Empty(page.FindAll("a[href^='schedule']"));   // the app has no Schedule page

        // A fixture not on FullTime: delete it, or keep it – as on Review FullTime.
        var delete = page.Find("#issues button[title^='Delete it']");
        Reconciliation.ApplyAsync("FullTime", Arg.Any<IReadOnlyDictionary<string, Resolution>>(), Arg.Any<CancellationToken>())
            .Returns(new ReconciliationApplyResultDto());
        var itemId = delete.GetAttribute("value")!.Split('|')[0];
        await delete.ClickAsync(new());
        await Reconciliation.Received(1).ApplyAsync("FullTime",
            Arg.Is<IReadOnlyDictionary<string, Resolution>>(c => c.Count == 1 && c[itemId] == Resolution.UseSource), Arg.Any<CancellationToken>());
        Assert.NotEmpty(page.FindAll("#issues button[title^='Keep Fixture Manager']"));
    }

    [Fact]
    public async Task Signed_in_the_page_is_grouped_with_the_venue_and_allocation_filters_hidden_and_the_toggle_shows_the_list()
    {
        var home = Fixture("Home Hill", home: true);
        var away = Fixture("Away Albion", home: false);
        Fixtures.GetFixturesAsync(Arg.Any<FixtureQuery?>(), Arg.Any<CancellationToken>()).Returns([home, away]);
        Teams.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns([lions]);
        Reconciliation.GetWeekAsync("FullTime", Monday, Sunday, Arg.Any<CancellationToken>()).Returns(new ReconciliationWeekDto());

        // Grouped (default), even with a venue filter in the address: it's hidden, so it isn't applied.
        GoTo($"gameweek?matchday={Sunday:dd-MMM-yyyy}&venue=home");
        var grouped = Render<Gameweek>();
        await grouped.WaitForStateAsync(() => !grouped.Find("button[value='Allocate']").HasAttribute("disabled"), TimeSpan.FromSeconds(5));
        Assert.NotEmpty(grouped.FindAll("#issues"));
        Assert.DoesNotContain("Venue", FilterLabels(grouped));
        Assert.DoesNotContain("Allocation", FilterLabels(grouped));
        Assert.Contains("Away Albion", grouped.Find("#nopitch").TextContent);
        Assert.Equal("true", ViewLink(grouped, "Grouped").GetAttribute("aria-current"));
        Assert.Null(ViewLink(grouped, "List").GetAttribute("aria-current"));
        Assert.Contains("view=list", ViewLink(grouped, "List").GetAttribute("href"));

        // List: one table, every filter, and the venue filter applies again.
        GoTo($"gameweek?matchday={Sunday:dd-MMM-yyyy}&venue=home&view=list");
        var list = Render<Gameweek>();
        await list.WaitForStateAsync(() => !list.Find("button[value='Allocate']").HasAttribute("disabled"), TimeSpan.FromSeconds(5));
        Assert.Empty(list.FindAll("#issues"));
        Assert.Contains("Venue", FilterLabels(list));
        Assert.Contains("Home Hill", list.Markup);
        Assert.DoesNotContain("Away Albion", list.Markup);
        Assert.Equal("true", ViewLink(list, "List").GetAttribute("aria-current"));
        Assert.DoesNotContain("view=", ViewLink(list, "Grouped").GetAttribute("href"));
    }

    private static AngleSharp.Dom.IElement ViewLink(IRenderedComponent<Gameweek> page, string name) =>
        page.FindAll("[aria-label='View'] a").Single(a => a.TextContent.Trim() == name);

    private static List<string> FilterLabels(IRenderedComponent<Gameweek> page) =>
        [.. page.FindAll(".filter-label").Select(l => l.TextContent.Trim())];

    [Fact]
    public async Task Loading_allocates_nothing_but_after_Allocate_a_fixture_it_could_not_place_is_an_issue()
    {
        // Pitch 2 holds one 9v9 and has no floodlights: five 90-minute games from 09:30 – the fifth would end at 17:00,
        // after sunset in December.
        var games = Enumerable.Range(1, 5).Select(i => Fixture($"Team {i} FC", home: true)).ToList();
        Fixtures.GetFixturesAsync(Arg.Any<FixtureQuery?>(), Arg.Any<CancellationToken>()).Returns(games);
        Teams.GetTeamsAsync(Arg.Any<CancellationToken>()).Returns([lions]);
        Fixtures.SetAllocationAsync(Arg.Any<Guid>(), Arg.Any<FixtureAllocationDto>(), Arg.Any<CancellationToken>())
            .Returns(call => ServiceResult<FixtureAllocationDto>.Success(call.Arg<FixtureAllocationDto>()));
        AllocationSettings.GetSettingsAsync(Arg.Any<CancellationToken>()).Returns(new AllocationSettings
        {
            Pitches = [Pitch2],
            AgeGroups = [new() { AgeGroup = AgeGroup.U12, Pitches = [Pitch2.PitchId] }],
        });
        Reconciliation.GetWeekAsync("FullTime", Monday, Sunday, Arg.Any<CancellationToken>()).Returns(new ReconciliationWeekDto());
        GoTo($"gameweek?matchday={Sunday:dd-MMM-yyyy}");

        var page = Render<Gameweek>();
        await page.WaitForStateAsync(() => !page.Find("button[value='Allocate']").HasAttribute("disabled"), TimeSpan.FromSeconds(5));
        Assert.DoesNotContain("Couldn't be allocated", page.Find("#issues").TextContent);   // loading doesn't allocate
        await Fixtures.DidNotReceive().SetAllocationAsync(Arg.Any<Guid>(), Arg.Any<FixtureAllocationDto>(), Arg.Any<CancellationToken>());

        await page.Find("button[value='Allocate']").ClickAsync(new());

        Assert.Contains("Couldn't be allocated: No space on Pitch 2", page.Find("#issues").TextContent);
    }
}
