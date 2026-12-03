using FixtureManagement.Shared.Reconciliation;
using FixtureManagement.FullTime;

namespace FixtureManagement.Tests.FullTime;

/// <summary>
/// The JPL schedule page as GotSport served it on 2026-12-03 (structure copied from the real page; links and
/// attributes trimmed): one table per match under "hidden-xs", our side found by its team id in the team links.
/// </summary>
public class JplScheduleParserTests
{
    internal static readonly TeamDto U10 = new()
    {
        Id = Guid.NewGuid(), Name = "JPL Black", AgeGroup = AgeGroup.U10, League = League.JPL,
        JplCompetitionId = "59434", JplTeamId = "4484555",
    };

    private const string Club = "Thame United";

    private static string Match(string number, string date, string time, string note, string home, string homeId,
        string result, string away, string awayId, string venue, string division) => $"""
        <div class="table-responsive"><table class="table table-bordered table-condensed table-hover">
          <thead><tr class="thead-dark"><th>Match #</th><th>Time</th><th>Home Team</th><th>Results</th><th>Away Team</th><th>Location</th><th>Division</th></tr></thead>
          <tbody><tr class="fz-sm">
            <td>{number}</td>
            <td>{date}{(time.Length > 0 ? $"<div class=\"text-color\">{time}</div>" : "")}{(note.Length > 0 ? $"<div>{note}</div>" : "")}</td>
            <td class=""><img class="match-img-sm"><a href="/org_event/events/59434/schedules?team={homeId}">{home}</a></td>
            <td class="text-center"><a href="/org_event/events/59434/schedules?group=1&amp;match=2">{result}</a></td>
            <td class=""><img class="match-img-sm"><a href="/org_event/events/59434/schedules?team={awayId}">{away}</a></td>
            <td><ul><li><a href="/org_event/events/59434/schedules?pitch=3">{venue}</a></li></ul></td>
            <td><a href="/org_event/events/59434/schedules?group=4">{division}</a></td>
          </tr></tbody>
        </table></div>
        """;

    private static readonly string MatchTables = $"""
        {Match("2001", "Dec 05, 2026", "3:50 PM GMT", "Regional Play Off", "Monksbrook Youth FC U10 Blacks", "900", "-", "Thame United Football Club U10 Blacks", "4484555", "CVF Stoneham Lane Football Complex (U8-U11) - Pitch 1d", "Southampton Trophy")}
        {Match("1853", "Oct 17, 2026", "3:30 PM BST", "Scheduled", "Oxfordshire Regional Talent Centre U10", "901", "0 - 3", "Thame United Football Club U10 Blacks", "4484555", "CVF Thame United - Pitch 2", "Thame Trophy")}
        {Match("1860", "Oct 31, 2026", "4:30 PM GMT", "", "Thame United Football Club U10 Blacks", "4484555", "2 - 0", "Oxford City FC U10 White", "902", "CVF Thame: Cherwell School - Pitch 1", "Thame Trophy")}
        {Match("1870", "Jan 09, 2027", "", "TBA", "Thame United Football Club U10 Blacks", "4484555", "-", "Forza Youth FC U10", "903", "", "Thame Trophy")}
        {Match("1871", "Jan 16, 2027", "", "Postponed", "Player Forge U10 Fire", "904", "-", "Thame United Football Club U10 Blacks", "4484555", "", "Thame Trophy")}
        {Match("1999", "Jan 23, 2027", "10:00 AM GMT", "", "Thame United Football Club U10 Reds", "4484721", "-", "Basingstoke Town U10", "905", "", "Thame Cup")}
        """;

    internal static readonly string Page = $"""
        <html><body>
        <h4>Thame United Football Club U10 Blacks</h4>
        <a href="/org_event/events/59434/matches_export?team=4484555">Export Team Schedule</a>
        <div class="table-responsive small-margin-bottom"><table class="table table-bordered table-hover table-condensed">
          <thead><tr><th></th><th>Team</th><th>MP</th><th>W</th><th>L</th><th>D</th><th>PTS</th></tr></thead>
          <tbody><tr><td>1</td><td><a href="/splash/1/events/59434/schedules?team=4484555">Thame United Football Club U10 Blacks</a></td><td>5</td><td>5</td><td>0</td><td>0</td><td>15</td></tr></tbody>
        </table></div>
        <div class="row"><div class="col-md-12"><div class="hidden-xs">
        {MatchTables}
        </div></div></div>
        </body></html>
        """;

    private static List<SourceFixture> Parse() => JplScheduleParser.ParseTeamPage(Page, U10, Club);

    [Fact]
    public void Reads_each_of_our_matches_with_the_opponent_division_and_match_number()
    {
        var fixtures = Parse();

        Assert.Equal(["2001", "1853", "1860", "1870", "1871"], fixtures.Select(f => f.SourceFixtureId));     // not the U10 Reds' match
        var playOff = fixtures[0];
        Assert.Equal(U10.Id, playOff.TeamId);
        Assert.Equal(new DateOnly(2026, 12, 5), playOff.Date);
        Assert.Equal("Monksbrook Youth FC U10 Blacks", playOff.Opponent);
        Assert.Equal("Thame United Football Club U10 Blacks", playOff.SourceTeamName);
        Assert.Equal("Southampton Trophy", playOff.Competition);
        Assert.Equal(FixtureType.League, playOff.FixtureType);
    }

    [Fact]
    public void Home_means_at_our_venue_whatever_GotSport_lists_as_the_home_team()
    {
        var byMatch = Parse().ToDictionary(f => f.SourceFixtureId!);

        Assert.False(byMatch["2001"].IsHome);       // away team, away venue
        Assert.True(byMatch["1853"].IsHome);        // listed as the away team, but at CVF Thame United
        Assert.False(byMatch["1860"].IsHome);       // listed as the home team, but at Cherwell School
        Assert.True(byMatch["1870"].IsHome);        // no venue yet: GotSport's home team decides
        Assert.False(byMatch["1871"].IsHome);
    }

    [Fact]
    public void Notes_after_the_kick_off_time_become_the_status_except_Scheduled()
    {
        var byMatch = Parse().ToDictionary(f => f.SourceFixtureId!);

        Assert.Equal("Regional Play Off", byMatch["2001"].Status);
        Assert.Equal("", byMatch["1853"].Status);
        Assert.Equal("", byMatch["1860"].Status);
        Assert.Equal("TBA", byMatch["1870"].Status);
        Assert.Equal(new DateOnly(2027, 1, 9), byMatch["1870"].Date);
        Assert.Equal(FixtureType.Postponed, byMatch["1871"].FixtureType);
    }

    [Fact]
    public void A_match_on_the_page_twice_is_read_once()
    {
        var twice = Page.Replace("</body>", $"<div class=\"visible-xs\">{MatchTables}</div></body>");

        Assert.Equal(5, JplScheduleParser.ParseTeamPage(twice, U10, Club).Count);
    }

    [Theory]
    [InlineData("Oct 17, 2026 1:40 PM BST", 2026, 10, 17, "")]
    [InlineData("Dec 5, 2026 3:50 PM GMT Regional Play Off", 2026, 12, 5, "Regional Play Off")]
    [InlineData("Oct 03, 2026 Rescheduled", 2026, 10, 3, "Rescheduled")]
    [InlineData("Sep 26, 2026", 2026, 9, 26, "")]
    [InlineData("Sep 26, 2026 11:00 AM BST Scheduled", 2026, 9, 26, "")]
    public void Reads_the_time_cell(string text, int year, int month, int day, string status)
    {
        Assert.Equal((new DateOnly(year, month, day), status), JplScheduleParser.ReadTime(text));
    }

    [Fact]
    public void A_time_cell_without_a_date_is_to_be_confirmed()
    {
        Assert.Equal((null, "TBD"), JplScheduleParser.ReadTime("TBD"));
    }

    [Fact]
    public void Recognises_a_schedule_page_but_not_the_verify_check()
    {
        Assert.True(JplScheduleParser.LooksLikeASchedulePage(Page));
        Assert.False(JplScheduleParser.LooksLikeASchedulePage(VerifyPage));
    }

    internal const string VerifyPage = """
        <html><head><title>GotSport</title></head><body><h3>Please verify to continue</h3>
        <p>Verifying, please wait...</p><noscript>JavaScript is required to verify.</noscript></body></html>
        """;
}
