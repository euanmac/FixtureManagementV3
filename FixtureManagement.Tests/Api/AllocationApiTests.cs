using System.Net;
using System.Net.Http.Json;
using FixtureManagement.Server.Models;
using FixtureManagement.Shared.Allocation;
using Microsoft.AspNetCore.Mvc;

namespace FixtureManagement.Tests.Api;

public class AllocationApiTests(TestWebApplicationFactory factory) : IClassFixture<TestWebApplicationFactory>
{
    private const string AdminEmail = "allocation-admin@example.com";
    private const string AdminPassword = "Admin-Passw0rd!";
    private static readonly SemaphoreSlim AdminLock = new(1, 1);
    private static readonly HashSet<TestWebApplicationFactory> AdminCreated = [];

    private async Task<HttpClient> AdminClientAsync()
    {
        await AdminLock.WaitAsync();
        try
        {
            if (AdminCreated.Add(factory))
                await factory.CreateUserAsync(AdminEmail, AdminPassword, isAdmin: true);
        }
        finally { AdminLock.Release(); }
        return await factory.CreateAuthenticatedClientAsync(AdminEmail, AdminPassword);
    }

    [Fact]
    public async Task Signed_in_users_can_read_the_settings_but_only_admins_can_save_them()
    {
        var pitch = new Pitch { Id = Guid.NewGuid(), Name = "Allocation Pitch", DisplayOrder = 99 };
        await factory.SeedAsync(pitch);
        var user = await factory.CreateAuthenticatedClientAsync();
        var admin = await AdminClientAsync();
        var settings = new AllocationSettings
        {
            Pitches = [new() { PitchId = pitch.Id, Floodlit = true, GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._7v7] = 2 } }],
            AgeGroups = [new() { AgeGroup = AgeGroup.U9, Pitches = [pitch.Id], Duration = TimeSpan.FromMinutes(75) }],
            Leagues = [new() { League = League.OxGirls, EarliestKickOff = new(10, 0), LatestKickOff = new(12, 0) }],
        };

        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/allocation/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PutAsJsonAsync("/api/allocation/settings", settings)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/api/allocation/settings", settings)).StatusCode);

        var loaded = await user.GetFromJsonAsync<AllocationSettings>("/api/allocation/settings");
        var loadedPitch = loaded!.Pitches.Single(p => p.PitchId == pitch.Id);
        Assert.True(loadedPitch.Floodlit);
        Assert.Equal(2, loadedPitch.GamesAtOnce[TeamSize._7v7]);
        Assert.Equal(TimeSpan.FromMinutes(75), Assert.Single(loaded.AgeGroups).Duration);
        Assert.Equal(settings.Leagues, loaded.Leagues);
    }

    [Fact]
    public async Task Invalid_settings_get_a_validation_problem()
    {
        var admin = await AdminClientAsync();

        var response = await admin.PutAsJsonAsync("/api/allocation/settings",
            new AllocationSettings { AgeGroups = [new() { AgeGroup = AgeGroup.U9, Duration = TimeSpan.Zero }] });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("AgeGroups[0].Duration", (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!.Errors.Keys);
    }
}
