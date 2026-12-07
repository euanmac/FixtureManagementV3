using System.Net;
using System.Text.RegularExpressions;
using FixtureManagement.Server.Models;
using FixtureManagement.Shared.Allocation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FixtureManagement.Tests.Api;

/// <summary>Gameweek's Allocate / Clear buttons on the static website: form posts, as a browser sends them.</summary>
public class GameweekAllocationPageTests(TestWebApplicationFactory factory) : IClassFixture<TestWebApplicationFactory>
{
    private static readonly DateOnly Sunday = new(2027, 1, 10);
    private static readonly string Url = $"/gameweek?matchday={Sunday:dd-MMM-yyyy}";

    [Fact]
    public async Task Allocate_saves_unconfirmed_allocations_and_Clear_asks_then_removes_them()
    {
        var pitch = new Pitch { Id = Guid.NewGuid(), Name = "Pitch 2", DisplayOrder = 1 };
        var team = new Team { Id = Guid.NewGuid(), Name = "Owls", AgeGroup = AgeGroup.U11, League = League.SouthBucksMini };
        var fixture = new Fixture { Id = Guid.NewGuid(), TeamId = team.Id, Date = Sunday, IsHome = true, Opponent = "Rivals", FixtureType = FixtureType.League };
        await factory.SeedAsync(pitch, team, fixture);
        using (var scope = factory.Services.CreateScope())
        {
            var saved = await scope.ServiceProvider.GetRequiredService<IAllocationSettingsService>().SaveSettingsAsync(new AllocationSettings
            {
                Pitches = [new() { PitchId = pitch.Id, GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._9v9] = 1 } }],
                AgeGroups = [new() { AgeGroup = AgeGroup.U11, Pitches = [pitch.Id] }],
            });
            Assert.True(saved.Succeeded);
        }
        var client = await factory.CreateAuthenticatedClientAsync();

        var allocated = await PostAsync(client, "Allocate");
        Assert.Contains("Allocated 1 fixture (unconfirmed)", allocated);
        var allocation = await AllocationAsync(fixture.Id);
        Assert.Equal((pitch.Id, new TimeOnly(9, 30), false), (allocation!.PitchId, allocation.Start, allocation.IsConfirmed));

        Assert.Contains("Nothing to allocate", await PostAsync(client, "Allocate"));           // again: only fills gaps

        Assert.Contains("Remove the 1 unconfirmed allocation this week?", await PostAsync(client, "Clear"));
        Assert.NotNull(await AllocationAsync(fixture.Id));                                       // asked, not done

        Assert.Contains("Removed 1 unconfirmed allocation.", await PostAsync(client, "ClearConfirmed"));
        Assert.Null(await AllocationAsync(fixture.Id));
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

    private async Task<FixtureAllocation?> AllocationAsync(Guid fixtureId)
    {
        using var scope = factory.Services.CreateScope();
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDBContext>>().CreateDbContextAsync();
        return await db.FixtureAllocation.AsNoTracking().SingleOrDefaultAsync(a => a.FixtureId == fixtureId);
    }
}
