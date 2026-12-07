using System.Net;
using System.Text.RegularExpressions;
using FixtureManagement.Server.Models;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FixtureManagement.Tests.Api;

/// <summary>/fixtures/allocate on the static website: after Save it goes back to the page it was opened from.</summary>
public class AllocatePageTests(TestWebApplicationFactory factory) : IClassFixture<TestWebApplicationFactory>
{
    [Fact]
    public async Task Save_goes_back_to_the_page_it_came_from()
    {
        var pitch = new Pitch { Id = Guid.NewGuid(), Name = "Pitch 2", DisplayOrder = 1 };
        var team = new Team { Id = Guid.NewGuid(), Name = "Owls", AgeGroup = AgeGroup.U11, League = League.SouthBucksMini };
        var fixture = new Fixture { Id = Guid.NewGuid(), TeamId = team.Id, Date = new DateOnly(2027, 1, 10), IsHome = true, Opponent = "Rivals", FixtureType = FixtureType.League };
        await factory.SeedAsync(pitch, team, fixture);
        var client = await factory.CreateAuthenticatedClientAsync(TestWebApplicationFactory.UserEmail, TestWebApplicationFactory.UserPassword,
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // As Gameweek builds the link: the whole address of the page, escaped.
        var from = "http://localhost/gameweek/sections?matchday=10-Jan-2027&venue=home";
        var url = $"/fixtures/allocate?id={fixture.Id}&returnUrl={Uri.EscapeDataString(from)}";
        var form = await client.GetStringAsync(url);
        var token = WebUtility.HtmlDecode(Regex.Match(form, "<input[^>]*name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("blazor-enhanced-nav", "on");          // as the browser sends an enhanced form post
        request.Headers.Accept.ParseAdd("text/html; blazor-enhanced-nav=on");
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "create",
            ["__RequestVerificationToken"] = token,
            ["FixtureAllocation.PitchId"] = pitch.Id.ToString(),
            ["FixtureAllocation.Start"] = "09:30",
            ["FixtureAllocation.Duration"] = "01:30:00",
            ["FixtureAllocation.IsConfirmed"] = "false",
            ["Action"] = "add",
        });
        var response = await client.SendAsync(request);

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Found or HttpStatusCode.SeeOther,
            $"{response.StatusCode}: {body[..Math.Min(400, body.Length)]}");
        Assert.Equal(from, response.Headers.Location?.ToString());
    }
}
