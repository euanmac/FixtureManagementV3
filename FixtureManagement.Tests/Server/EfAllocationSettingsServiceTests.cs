using FixtureManagement.Server.Services;
using FixtureManagement.Shared.Allocation;

namespace FixtureManagement.Tests.Server;

public sealed class EfAllocationSettingsServiceTests : IDisposable
{
    private readonly SqliteTestDb _db = new();
    private readonly EfAllocationSettingsService _service;

    public EfAllocationSettingsServiceTests() => _service = new EfAllocationSettingsService(_db);

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Before_anything_is_saved_every_pitch_is_listed_with_the_defaults()
    {
        var second = await _db.AddPitchAsync("Pitch 2", displayOrder: 2);
        var first = await _db.AddPitchAsync("Large 3G", displayOrder: 1);
        await _db.AddTeamAsync();

        var settings = await _service.GetSettingsAsync();

        Assert.Equal([first.Id, second.Id], settings.Pitches.Select(p => p.PitchId));
        Assert.Equal("Large 3G", settings.Pitches[0].Name);
        Assert.All(settings.Pitches, p => Assert.True(p.CanAllocate && !p.Floodlit && p.GamesAtOnce.Count == 0));
        Assert.Equal(new TimeOnly(9, 30), settings.DayStart);
        Assert.Equal(AllocationSettings.DefaultLatitude, settings.Latitude);
        Assert.Empty(settings.AgeGroups);
        Assert.Empty(settings.Leagues);
        Assert.Empty(settings.Teams);   // teams without overrides aren't listed
    }

    [Fact]
    public async Task Saved_settings_come_back_the_same()
    {
        var g3 = await _db.AddPitchAsync("Large 3G", 1);
        var p2 = await _db.AddPitchAsync("Pitch 2", 2);
        var team = await _db.AddTeamAsync("Lions", AgeGroup.U8);
        var saved = new AllocationSettings
        {
            DayStart = new(9, 0),
            ChangeoverGap = TimeSpan.FromMinutes(10),
            SunsetMargin = TimeSpan.FromMinutes(15),
            Latitude = 51.5,
            Longitude = -1.2,
            Pitches =
            [
                new() { PitchId = g3.Id, Floodlit = true, GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._5v5] = 4, [TeamSize._7v7] = 2 } },
                new() { PitchId = p2.Id, CanAllocate = false, GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._11v11] = 1 } },
            ],
            AgeGroups =
            [
                new() { AgeGroup = AgeGroup.U8, Pitches = [p2.Id, g3.Id], Duration = TimeSpan.FromMinutes(60), Format = new MatchFormat(TeamSize._5v5, 2) },
                new() { AgeGroup = AgeGroup.U14, Pitches = [p2.Id] },
            ],
            Leagues = [new() { League = League.OxGirls, AutoAllocate = false, EarliestKickOff = new(10, 0), LatestKickOff = new(10, 0) }],
            Teams = [new() { TeamId = team.Id, PitchId = g3.Id, KickOff = new(11, 0), Format = new MatchFormat(TeamSize._7v7), AutoAllocate = true }],
        };

        Assert.True((await _service.SaveSettingsAsync(saved)).Succeeded);
        var loaded = await _service.GetSettingsAsync();

        Assert.Equal((new TimeOnly(9, 0), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(15), 51.5, -1.2),
            (loaded.DayStart, loaded.ChangeoverGap, loaded.SunsetMargin, loaded.Latitude, loaded.Longitude));
        Assert.True(loaded.Pitches[0].Floodlit);
        Assert.Equal(saved.Pitches[0].GamesAtOnce, loaded.Pitches[0].GamesAtOnce);
        Assert.False(loaded.Pitches[1].CanAllocate);
        Assert.Equal([p2.Id, g3.Id], loaded.AgeGroups[0].Pitches);   // preference order kept
        Assert.Equal((TimeSpan.FromMinutes(60), new MatchFormat(TeamSize._5v5, 2)), (loaded.AgeGroups[0].Duration, loaded.AgeGroups[0].Format));
        Assert.Equal((AllocationSettings.DefaultDuration, (MatchFormat?)null), (loaded.AgeGroups[1].Duration, loaded.AgeGroups[1].Format));
        Assert.Equal(saved.Leagues, loaded.Leagues);
        Assert.Equal(new TimeOnly(10, 0), loaded.Leagues[0].FixedKickOff);
        Assert.Equal(saved.Teams, loaded.Teams);
    }

    [Fact]
    public async Task Saving_replaces_everything_so_what_is_left_out_goes_back_to_the_defaults()
    {
        var pitch = await _db.AddPitchAsync();
        var team = await _db.AddTeamAsync();
        await _service.SaveSettingsAsync(new AllocationSettings
        {
            Pitches = [new() { PitchId = pitch.Id, Floodlit = true, GamesAtOnce = new Dictionary<TeamSize, int> { [TeamSize._9v9] = 1 } }],
            AgeGroups = [new() { AgeGroup = AgeGroup.U10, Pitches = [pitch.Id] }],
            Leagues = [new() { League = League.JPL, AutoAllocate = false }],
            Teams = [new() { TeamId = team.Id, AutoAllocate = false }],
        });

        Assert.True((await _service.SaveSettingsAsync(new AllocationSettings())).Succeeded);
        var loaded = await _service.GetSettingsAsync();

        var reset = Assert.Single(loaded.Pitches);
        Assert.True(reset.CanAllocate && !reset.Floodlit && reset.GamesAtOnce.Count == 0);
        Assert.Empty(loaded.AgeGroups);
        Assert.Empty(loaded.Leagues);
        Assert.Empty(loaded.Teams);
    }

    [Fact]
    public async Task Invalid_settings_are_refused_with_field_errors_and_nothing_is_saved()
    {
        var pitch = await _db.AddPitchAsync();
        var settings = new AllocationSettings
        {
            ChangeoverGap = TimeSpan.FromMinutes(-5),
            Pitches = [new() { PitchId = Guid.NewGuid() }],
            AgeGroups =
            [
                new() { AgeGroup = AgeGroup.U9, Pitches = [pitch.Id, pitch.Id], Duration = TimeSpan.FromMinutes(5) },
                new() { AgeGroup = AgeGroup.U9, Format = new MatchFormat(TeamSize._5v5, 0) },
            ],
            Leagues = [new() { League = League.OxGirls, EarliestKickOff = new(11, 0), LatestKickOff = new(10, 0) }],
            Teams = [new() { TeamId = Guid.NewGuid(), PitchId = Guid.NewGuid() }],
        };

        var result = await _service.SaveSettingsAsync(settings);

        Assert.Equal(ServiceStatus.Invalid, result.Status);
        Assert.Equal(
            ["AgeGroups[0].Duration", "AgeGroups[0].Pitches", "AgeGroups[1].AgeGroup", "AgeGroups[1].Format", "ChangeoverGap",
             "Leagues[0].LatestKickOff", "Pitches[0].PitchId", "Teams[0].PitchId", "Teams[0].TeamId"],
            result.Errors.Keys.Order());
        Assert.Empty((await _service.GetSettingsAsync()).AgeGroups);
    }
}
