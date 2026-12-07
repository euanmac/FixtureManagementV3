using System.Net;
using System.Text.RegularExpressions;
using FixtureManagement.Server.Models;
using FixtureManagement.Shared.Allocation;
using FixtureManagement.Shared.Reconciliation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FixtureManagement.Tests.Api;

/// <summary>/gameweek/sections on the static website: fixtures sorted into Issues / Ready to allocate / Allocated.</summary>
public class GameweekSectionsPageTests(TestWebApplicationFactory factory) : IClassFixture<TestWebApplicationFactory>
{
    private static readonly DateOnly Sunday = new(2027, 1, 17);
    private static readonly string Url = $"/gameweek/sections?matchday={Sunday:dd-MMM-yyyy}";

    [Fact]
    public async Task Fixtures_go_in_the_right_section_and_Allocate_moves_ready_ones_to_Allocated()
    {
        var pitch2 = new Pitch { Id = Guid.NewGuid(), Name = "Pitch 2", DisplayOrder = 1 };
        var pitch3 = new Pitch { Id = Guid.NewGuid(), Name = "Pitch 3", DisplayOrder = 2 };
        var owls = new Team { Id = Guid.NewGuid(), Name = "Owls", AgeGroup = AgeGroup.U11, League = League.SouthBucksMini };
        var hawks = new Team { Id = Guid.NewGuid(), Name = "Hawks", AgeGroup = AgeGroup.U12, League = League.SouthBucksMini };
        var ready = new Fixture { Id = Guid.NewGuid(), TeamId = owls.Id, Date = Sunday, IsHome = true, Opponent = "Ready Rovers", FixtureType = FixtureType.League };
        var away = new Fixture { Id = Guid.NewGuid(), TeamId = owls.Id, Date = Sunday.AddDays(-1), IsHome = false, Opponent = "Away Albion", FixtureType = FixtureType.League };
        var wrongPitch = new Fixture { Id = Guid.NewGuid(), TeamId = hawks.Id, Date = Sunday, IsHome = true, Opponent = "Wrong Pitch Wanderers", FixtureType = FixtureType.League };
        var allocation = new FixtureAllocation
        {
            Id = Guid.NewGuid(), FixtureId = wrongPitch.Id, PitchId = pitch3.Id, Start = new TimeOnly(9, 30), Duration = TimeSpan.FromMinutes(90), IsConfirmed = true,
        };
        await factory.SeedAsync(pitch2, pitch3, owls, hawks, ready, away, wrongPitch, allocation);
        using (var scope = factory.Services.CreateScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<IAllocationSettingsService>().SaveSettingsAsync(new AllocationSettings
            {
                Pitches =
                [
                    new() { PitchId = pitch2.Id, GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._9v9] = 1 } },
                    new() { PitchId = pitch3.Id, GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._9v9] = 1 } },
                ],
                AgeGroups =
                [
                    new() { AgeGroup = AgeGroup.U11, Pitches = [pitch2.Id] },
                    new() { AgeGroup = AgeGroup.U12, Pitches = [pitch2.Id] },   // not Pitch 3
                ],
            });
            Assert.True(saved.Succeeded);
        }
        var client = await factory.CreateAuthenticatedClientAsync();

        var page = WebUtility.HtmlDecode(await client.GetStringAsync(Url));

        Assert.Contains("Wrong Pitch Wanderers", Section(page, "issues"));
        Assert.Contains("Pitch 3 isn't one of its pitches (Pitch 2)", Section(page, "issues"));
        Assert.Contains("Ready Rovers", Section(page, "ready"));
        Assert.Contains("Away Albion", Section(page, "nopitch"));
        Assert.Contains($"href=\"schedule?date={Sunday.AddDays(-1):yyyy-MM-dd}\"", page);   // the gameweek's Saturday

        var allocated = await PostAsync(client, "Allocate");
        Assert.Contains("Allocated 1 fixture (unconfirmed)", allocated);
        Assert.Contains("Ready Rovers", Section(allocated, "allocated"));
        Assert.Contains("1 to confirm", Section(allocated, "allocated"));       // allocated unconfirmed: yellow badge
        Assert.DoesNotContain("confirmed</span>", Section(allocated, "allocated"));   // none confirmed yet: no green badge
    }

    [Fact]
    public async Task A_fixture_only_on_FullTime_can_be_added_from_its_row()
    {
        var sunday = Sunday.AddDays(14);
        var url = $"/gameweek/sections?matchday={sunday:dd-MMM-yyyy}";
        var team = new Team { Id = Guid.NewGuid(), Name = "Kestrels", AgeGroup = AgeGroup.U10, League = League.SouthBucksMini, FullTimeLeagueId = "1", FullTimeTeamId = "2" };
        await factory.SeedAsync(team);
        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ISourceUploadService>().SaveUploadAsync(new SourceUploadDto
            {
                Source = "FullTime", SourceName = "FullTime", UploadedAt = DateTime.UtcNow, UploadedBy = "me@example.com",
                From = sunday.AddDays(-30), To = DateOnly.MaxValue, TeamIds = [team.Id],
                Fixtures = [new SourceFixture { TeamId = team.Id, Date = sunday, Opponent = "New Town", IsHome = true, FixtureType = FixtureType.League }],
            });
        var client = await factory.CreateAuthenticatedClientAsync();

        var page = await client.GetStringAsync(url);
        var button = Regex.Match(page, "<button[^>]*name=\"RowAction\"[^>]*value=\"([^\"]+\\|UseSource)\"");
        Assert.True(button.Success, "no add button");
        var rowAction = WebUtility.HtmlDecode(button.Groups[1].Value);
        var formName = $"row-{rowAction.Split('|')[0]}";
        var token = WebUtility.HtmlDecode(Regex.Match(page, "<input[^>]*name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);

        var response = await client.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = formName,
            ["__RequestVerificationToken"] = token,
            ["RowAction"] = rowAction,
        }));
        Assert.True(response.IsSuccessStatusCode, response.StatusCode.ToString());

        using var check = factory.Services.CreateScope();
        await using var db = await check.ServiceProvider.GetRequiredService<IDbContextFactory<AppDBContext>>().CreateDbContextAsync();
        Assert.True(await db.Fixture.AnyAsync(f => f.TeamId == team.Id && f.Date == sunday && f.Opponent == "New Town"));
    }

    /// <summary>The markup of one section (from its id to the next section, or the end).</summary>
    private static string Section(string page, string id)
    {
        var start = page.IndexOf($"id=\"{id}\"", StringComparison.Ordinal);
        Assert.True(start >= 0, $"no section {id}");
        var next = page.IndexOf("<details", start, StringComparison.Ordinal);
        return next < 0 ? page[start..] : page[start..next];
    }

    private static async Task<string> PostAsync(HttpClient client, string action)
    {
        var form = await client.GetStringAsync(Url);
        var token = WebUtility.HtmlDecode(Regex.Match(form, "<input[^>]*name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        var response = await client.PostAsync(Url, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "Action",
            ["__RequestVerificationToken"] = token,
            ["FormAction"] = action,
        }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }
}
