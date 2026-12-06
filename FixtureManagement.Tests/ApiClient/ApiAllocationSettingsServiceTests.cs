using FixtureManagement.ApiClient;
using FixtureManagement.Server.Models;
using FixtureManagement.Shared.Allocation;
using FixtureManagement.Tests.Api;

namespace FixtureManagement.Tests.ApiClient;

public class ApiAllocationSettingsServiceTests(TestWebApplicationFactory factory) : ApiClientTestBase(factory)
{
    [Fact]
    public async Task Settings_round_trip_for_an_admin_and_others_can_only_read()
    {
        var pitch = new Pitch { Id = Guid.NewGuid(), Name = "Client Pitch", DisplayOrder = 50 };
        await Factory.SeedAsync(pitch);
        await Factory.CreateUserAsync("client-admin@example.com", "Admin-Passw0rd!", isAdmin: true);
        var adminSession = new ApiSession();
        Assert.True(await new ApiAuthClient(Factory.CreateClient(), adminSession).LoginAsync("client-admin@example.com", "Admin-Passw0rd!"));
        var admin = new ApiAllocationSettingsService(Factory.CreateDefaultClient(
            new BearerTokenHandler(adminSession, new ApiAuthClient(Factory.CreateClient(), adminSession))));
        var user = new ApiAllocationSettingsService(Api());
        var settings = new AllocationSettings
        {
            DayStart = new(9, 15),
            Pitches = [new() { PitchId = pitch.Id, GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._5v5] = 4 } }],
            AgeGroups = [new() { AgeGroup = AgeGroup.U8, Pitches = [pitch.Id], Format = new MatchFormat(TeamSize._5v5, 2) }],
        };

        await Assert.ThrowsAsync<ApiAuthenticationException>(() => user.SaveSettingsAsync(settings));
        Assert.True((await admin.SaveSettingsAsync(settings)).Succeeded);
        var invalid = await admin.SaveSettingsAsync(settings with { ChangeoverGap = TimeSpan.FromHours(-1) });
        var loaded = await user.GetSettingsAsync();

        Assert.Equal(ServiceStatus.Invalid, invalid.Status);
        Assert.Equal(new TimeOnly(9, 15), loaded.DayStart);
        Assert.Equal(4, loaded.Pitches.Single(p => p.PitchId == pitch.Id).GamesAtOnce[TeamSize._5v5]);
        Assert.Equal(new MatchFormat(TeamSize._5v5, 2), Assert.Single(loaded.AgeGroups).Format);
    }
}
