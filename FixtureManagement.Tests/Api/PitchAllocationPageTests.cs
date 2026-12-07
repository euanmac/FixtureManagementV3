using System.Net;
using System.Text.RegularExpressions;
using FixtureManagement.Server.Models;
using FixtureManagement.Shared.Allocation;
using Microsoft.Extensions.DependencyInjection;

namespace FixtureManagement.Tests.Api;

/// <summary>Settings → Pitch allocation, driven like a browser: read every field the page renders, change some, post them all.</summary>
public class PitchAllocationPageTests(TestWebApplicationFactory factory) : IClassFixture<TestWebApplicationFactory>
{
    private const string Url = "/settings/allocation";
    private const string AdminEmail = "page-admin@example.com";
    private const string AdminPassword = "Admin-Passw0rd!";
    private static readonly SemaphoreSlim Setup = new(1, 1);
    private static readonly HashSet<TestWebApplicationFactory> Prepared = [];
    private static readonly Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions NoRedirects = new() { AllowAutoRedirect = false };

    private static readonly Pitch G3 = new() { Id = Guid.NewGuid(), Name = "Large 3G", DisplayOrder = 1 };
    private static readonly Pitch P2 = new() { Id = Guid.NewGuid(), Name = "Pitch 2", DisplayOrder = 2 };
    private static readonly Team Lions = new() { Id = Guid.NewGuid(), Name = "Lions", AgeGroup = AgeGroup.U9, League = League.OxGirls };

    /// <summary>Two pitches, a U9 team and one U9 game on Pitch 2 this season (so the page has something to suggest).</summary>
    private async Task<HttpClient> AdminClientAsync()
    {
        await Setup.WaitAsync();
        try
        {
            if (Prepared.Add(factory))
            {
                await factory.CreateUserAsync(AdminEmail, AdminPassword, isAdmin: true);
                var fixtureId = Guid.NewGuid();
                await factory.SeedAsync(new Pitch { Id = G3.Id, Name = G3.Name, DisplayOrder = 1 }, new Pitch { Id = P2.Id, Name = P2.Name, DisplayOrder = 2 },
                    new Team { Id = Lions.Id, Name = Lions.Name, AgeGroup = Lions.AgeGroup, League = Lions.League },
                    new Fixture
                    {
                        Id = fixtureId, TeamId = Lions.Id, Date = DateOnly.FromDateTime(DateTime.Today), IsHome = true, Opponent = "Rivals",
                        FixtureAllocation = new FixtureAllocation
                        {
                            Id = Guid.NewGuid(), FixtureId = fixtureId, PitchId = P2.Id, Start = new(10, 0), Duration = TimeSpan.FromMinutes(75),
                        },
                    });
            }
        }
        finally { Setup.Release(); }
        return await factory.CreateAuthenticatedClientAsync(AdminEmail, AdminPassword, NoRedirects);
    }

    private async Task<AllocationSettings> StoredAsync()
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IAllocationSettingsService>().GetSettingsAsync();
    }

    [Fact]
    public async Task Only_admins_can_open_it()
    {
        var anonymous = await factory.CreateClient(NoRedirects).GetAsync(Url);
        var user = await (await factory.CreateAuthenticatedClientAsync(
            TestWebApplicationFactory.UserEmail, TestWebApplicationFactory.UserPassword, NoRedirects)).GetAsync(Url);

        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, user.StatusCode);
    }

    [Fact]
    public async Task The_page_suggests_values_from_this_seasons_allocations_and_saves_what_is_posted()
    {
        var client = await AdminClientAsync();
        await SaveAsync(new AllocationSettings());   // start from nothing saved
        var html = await client.GetStringAsync(Url);
        var fields = Fields(html);

        Assert.Contains("filled in from this season", html);
        Assert.Equal("1", fields["Form.AgeGroups[3].Preferences[1]"]);   // U9 (4th row) on Pitch 2 (2nd column)
        Assert.Equal("75", fields["Form.AgeGroups[3].DurationMinutes"]);
        Assert.Equal("1", fields["Form.Pitches[1].Games7v7"]);
        Assert.True(bool.Parse(fields["Form.Pitches[0].CanAllocate"]));

        fields["Form.Pitches[0].Floodlit"] = "true";
        fields["Form.Pitches[0].Games5v5"] = "4";
        fields["Form.AgeGroups[2].Preferences[0]"] = "1";                 // U8 on the 3G, 5v5 × 2
        fields["Form.AgeGroups[2].FormatSize"] = "_5v5";
        fields["Form.AgeGroups[2].FormatGames"] = "2";
        var girls = LeagueRow(html, League.OxGirls);
        fields[$"Form.Leagues[{girls}].EarliestKickOff"] = "10:00";
        fields[$"Form.Leagues[{girls}].LatestKickOff"] = "12:00";
        fields["Form.Teams[0].KickOff"] = "11:00";
        fields["Form.Teams[0].AutoAllocate"] = "no";
        fields.Remove("Form.Pitches[1].CanAllocate");                     // untick: browsers don't post it

        var response = await PostAsync(client, html, fields);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("Settings saved.", await client.GetStringAsync(response.Headers.Location!.ToString()));
        var stored = await StoredAsync();
        Assert.True(stored.Pitches[0].Floodlit);
        Assert.Equal(4, stored.Pitches[0].GamesAtOnce[TeamSize._5v5]);
        Assert.False(stored.Pitches[1].CanAllocate);
        Assert.Equal([AgeGroup.U8, AgeGroup.U9], stored.AgeGroups.Select(a => a.AgeGroup));
        Assert.Equal(new MatchFormat(TeamSize._5v5, 2), stored.AgeGroups[0].Format);
        Assert.Equal([P2.Id], stored.AgeGroups[1].Pitches);
        Assert.Equal(TimeSpan.FromMinutes(75), stored.AgeGroups[1].Duration);
        Assert.Equal((League.OxGirls, true, new TimeOnly(10, 0), new TimeOnly(12, 0)),
            (stored.Leagues.Single().League, stored.Leagues[0].AutoAllocate, stored.Leagues[0].EarliestKickOff, stored.Leagues[0].LatestKickOff));
        Assert.Equal((Lions.Id, new TimeOnly(11, 0), false), (stored.Teams.Single().TeamId, stored.Teams[0].KickOff, stored.Teams[0].AutoAllocate));

        // Reopened, it shows what was saved (and suggests nothing).
        var reopened = await client.GetStringAsync(Url);
        var again = Fields(reopened);
        Assert.DoesNotContain("filled in from this season", reopened);
        Assert.True(bool.Parse(again["Form.Pitches[0].Floodlit"]));
        Assert.False(again.ContainsKey("Form.Pitches[1].CanAllocate"));
        Assert.Equal("_5v5", again["Form.AgeGroups[2].FormatSize"]);
        Assert.Equal("no", again["Form.Teams[0].AutoAllocate"]);
        Assert.Equal(new TimeOnly(11, 0), TimeOnly.Parse(again["Form.Teams[0].KickOff"]));
    }

    [Fact]
    public async Task Errors_are_shown_against_the_row_and_nothing_is_saved()
    {
        var client = await AdminClientAsync();
        await SaveAsync(new AllocationSettings());
        var html = await client.GetStringAsync(Url);
        var fields = Fields(html);
        var girls = LeagueRow(html, League.OxGirls);
        fields[$"Form.Leagues[{girls}].EarliestKickOff"] = "12:00";
        fields[$"Form.Leagues[{girls}].LatestKickOff"] = "10:00";

        var response = await PostAsync(client, html, fields);
        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Nothing was saved", page);
        Assert.Contains("Oxfordshire Girls Football League: Latest kick-off can't be before the earliest.", page);
        Assert.Empty((await StoredAsync()).Leagues);
    }

    [Fact]
    public async Task Every_field_entered_on_the_page_is_there_when_it_is_reopened()
    {
        var client = await AdminClientAsync();
        await SaveAsync(new AllocationSettings());
        var html = await client.GetStringAsync(Url);
        var fields = Fields(html);
        var pitchCount = fields.Keys.Count(k => k.EndsWith(".PitchId") && k.StartsWith("Form.Pitches["));
        var pitchIds = Enumerable.Range(0, pitchCount).Select(i => fields[$"Form.Pitches[{i}].PitchId"]).ToList();

        fields["Form.DayStart"] = "09:15";
        fields["Form.ChangeoverMinutes"] = "5";
        fields["Form.SunsetMarginMinutes"] = "20";
        fields["Form.Latitude"] = "51.5";
        fields["Form.Longitude"] = "-1.1";
        for (var p = 0; p < pitchCount; p++)
        {
            fields[$"Form.Pitches[{p}].CanAllocate"] = "True";
            fields[$"Form.Pitches[{p}].Floodlit"] = "True";
            foreach (var (size, n) in new[] { ("3v3", 8), ("5v5", 4), ("7v7", 2), ("9v9", 1), ("11v11", 1) })
                fields[$"Form.Pitches[{p}].Games{size}"] = (n + p).ToString();
        }
        var ageGroupRows = fields.Keys.Count(k => k.StartsWith("Form.AgeGroups[") && k.EndsWith("].AgeGroup"));
        for (var a = 0; a < ageGroupRows; a++)
        {
            for (var p = 0; p < pitchCount; p++)
                fields[$"Form.AgeGroups[{a}].Preferences[{p}]"] = (pitchCount - p).ToString();      // reverse order
            fields[$"Form.AgeGroups[{a}].DurationMinutes"] = (40 + a * 5).ToString();
            fields[$"Form.AgeGroups[{a}].FormatSize"] = a % 2 == 0 ? "_5v5" : "_7v7";
            fields[$"Form.AgeGroups[{a}].FormatGames"] = (1 + a % 3).ToString();
        }
        var leagueRows = fields.Keys.Count(k => k.StartsWith("Form.Leagues[") && k.EndsWith("].League"));
        for (var l = 0; l < leagueRows; l++)
        {
            if (l % 2 == 0) fields[$"Form.Leagues[{l}].ManualOnly"] = "True";
            fields[$"Form.Leagues[{l}].EarliestKickOff"] = "10:00";
            fields[$"Form.Leagues[{l}].LatestKickOff"] = "13:30";
        }
        fields["Form.Teams[0].PitchId"] = pitchIds[1];
        fields["Form.Teams[0].KickOff"] = "10:45";
        fields["Form.Teams[0].FormatSize"] = "_9v9";
        fields["Form.Teams[0].FormatGames"] = "2";
        fields["Form.Teams[0].AutoAllocate"] = "yes";

        var response = await PostAsync(client, html, fields);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var again = Fields(await client.GetStringAsync(Url));

        var lost = fields.Where(f => f.Key.StartsWith("Form.") && !SameValue(f.Value, again.GetValueOrDefault(f.Key)))
            .Select(f => $"{f.Key}: posted '{f.Value}', shown '{again.GetValueOrDefault(f.Key)}'").ToList();
        Assert.Empty(lost);
    }

    [Fact]
    public async Task Games_with_a_blank_size_mean_the_usual_size_that_many_times()
    {
        var client = await AdminClientAsync();
        await SaveAsync(new AllocationSettings());
        var html = await client.GetStringAsync(Url);
        var fields = Fields(html);
        fields["Form.AgeGroups[2].FormatGames"] = "2";                    // U8, size left blank (usual 5v5)
        fields["Form.Teams[0].FormatGames"] = "3";                        // Lions U9, size left blank

        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(client, html, fields)).StatusCode);
        var stored = await StoredAsync();

        Assert.Equal(new MatchFormat(TeamSize._5v5, 2), stored.AgeGroups.Single(a => a.AgeGroup == AgeGroup.U8).Format);
        Assert.Equal(new MatchFormat(TeamSize._7v7, 3), stored.Teams.Single(t => t.TeamId == Lions.Id).Format);
    }

    /// <summary>Equal as shown in a browser: times ("10:00" = "10:00:00"), ticks ("True" = "true") and numbers.</summary>
    private static bool SameValue(string posted, string? shown)
    {
        if (shown is null) return false;
        if (posted == shown) return true;
        if (TimeOnly.TryParse(posted, out var t1) && TimeOnly.TryParse(shown, out var t2)) return t1 == t2;
        if (bool.TryParse(posted, out var b1) && bool.TryParse(shown, out var b2)) return b1 == b2;
        return double.TryParse(posted, System.Globalization.CultureInfo.InvariantCulture, out var d1)
               && double.TryParse(shown, System.Globalization.CultureInfo.InvariantCulture, out var d2) && d1 == d2;
    }

    private async Task SaveAsync(AllocationSettings settings)
    {
        using var scope = factory.Services.CreateScope();
        Assert.True((await scope.ServiceProvider.GetRequiredService<IAllocationSettingsService>().SaveSettingsAsync(settings)).Succeeded);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string html, Dictionary<string, string> fields)
    {
        fields["_handler"] = "allocation";
        fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(
            Regex.Match(html, "<input[^>]*name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        return client.PostAsync(Url, new FormUrlEncodedContent(fields));
    }

    private static int LeagueRow(string html, League league) =>
        int.Parse(Regex.Match(html, $"name=\"Form\\.Leagues\\[(\\d+)\\]\\.League\" value=\"{league}\"").Groups[1].Value);

    /// <summary>What a browser would post: inputs (ticked checkboxes only) and each select's chosen option.</summary>
    private static Dictionary<string, string> Fields(string html)
    {
        static string? Attr(string tag, string name)
        {
            var match = Regex.Match(tag, $"\\s{name}=\"([^\"]*)\"");
            return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value) : null;
        }
        static bool Has(string tag, string name) => Regex.IsMatch(tag, $"\\s{name}(\\s|>|/|=)");

        var fields = new Dictionary<string, string>();
        foreach (Match input in Regex.Matches(html, "<input[^>]*>"))
        {
            var tag = input.Value;
            var name = Attr(tag, "name");
            if (name is null || !name.StartsWith("Form.")) continue;
            if (Attr(tag, "type") == "checkbox")
            {
                if (Has(tag, "checked")) fields[name] = Attr(tag, "value") ?? "true";
            }
            else fields[name] = Attr(tag, "value") ?? "";
        }
        foreach (Match select in Regex.Matches(html, "<select([^>]*)>(.*?)</select>", RegexOptions.Singleline))
        {
            var name = Attr(select.Groups[1].Value, "name");
            if (name is null) continue;
            var chosen = Regex.Matches(select.Groups[2].Value, "<option[^>]*>").Select(o => o.Value).FirstOrDefault(o => Has(o, "selected"));
            fields[name] = chosen is null ? "" : Attr(chosen, "value") ?? "";
        }
        return fields;
    }
}
