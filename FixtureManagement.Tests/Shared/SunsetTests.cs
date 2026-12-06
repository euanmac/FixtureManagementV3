using FixtureManagement.Shared.Allocation;

namespace FixtureManagement.Tests.Shared;

public class SunsetTests
{
    private const double LondonLatitude = 51.5072, LondonLongitude = -0.1276;

    // Published London sunsets (UK time), to within a few minutes.
    [Theory]
    [InlineData("2026-12-13", "15:51")]   // earliest sunset of the year, GMT
    [InlineData("2026-06-21", "21:21")]   // midsummer, BST
    [InlineData("2026-09-22", "18:59")]   // equinox, BST (sunrise-sunset.net)
    [InlineData("2026-03-22", "18:15")]   // before the clocks change, GMT
    public void London_sunset_in_UK_time(string date, string expected)
    {
        var sunset = Sunset.On(DateOnly.Parse(date), LondonLatitude, LondonLongitude);

        Assert.InRange(Minutes(sunset!.Value, TimeOnly.Parse(expected)), -3, 3);
    }

    [Fact]
    public void The_clocks_going_forward_moves_sunset_an_hour_later()
    {
        var saturday = Sunset.On(new DateOnly(2026, 3, 28), LondonLatitude, LondonLongitude)!.Value;
        var sunday = Sunset.On(new DateOnly(2026, 3, 29), LondonLatitude, LondonLongitude)!.Value;

        Assert.InRange(Minutes(sunday, saturday), 60, 63);
    }

    [Fact]
    public void Thame_is_west_of_London_so_the_sun_sets_a_few_minutes_later()
    {
        var day = new DateOnly(2026, 12, 6);
        var thame = Sunset.On(day, AllocationSettings.DefaultLatitude, AllocationSettings.DefaultLongitude)!.Value;
        var london = Sunset.On(day, LondonLatitude, LondonLongitude)!.Value;

        Assert.InRange(Minutes(thame, london), 1, 5);
    }

    private static double Minutes(TimeOnly a, TimeOnly b) => (a.ToTimeSpan() - b.ToTimeSpan()).TotalMinutes;
}
