using System.Globalization;
using System.Text.RegularExpressions;
using FixtureManagement.Shared.Dtos;
using FixtureManagement.Shared.Models;
using FixtureManagement.Shared.Reconciliation;
using HtmlAgilityPack;

namespace FixtureManagement.FullTime;

/// <summary>
/// Reads fixtures out of a Junior Premier League (JPL) team schedule page on GotSport (…/org_event/events/{event}/schedules?team={team}), as the
/// Junior Premier League publishes them. Pure (no network), so it can be tested with saved HTML.
///
/// The page has one table per match under a "hidden-xs" block, headed Match # | Time | Home Team | Results |
/// Away Team | Location | Division. The Time cell holds the date, then the kick-off time (in a div), then any note
/// ("Rescheduled", "Regional Play Off", "TBA" …). Our side is the team cell linking to our GotSport team id.
///
/// Home and away follow the venue, not GotSport's Home Team column, because most JPL games are at central venues:
/// a game is home (needs one of our pitches) when the Location names the club (e.g. "CVF Thame United - Pitch 1"),
/// away at any other venue, and only when no venue is given yet does GotSport's Home Team decide.
/// </summary>
public static partial class JplScheduleParser
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>A GotSport schedule page (as opposed to the "Please verify to continue" check or an error page).</summary>
    public static bool LooksLikeASchedulePage(string html) =>
        html.Contains("matches_export", StringComparison.Ordinal) || html.Contains("Match #", StringComparison.Ordinal);

    /// <param name="clubName">The club's name, e.g. "Thame United": a venue containing it is ours.</param>
    public static List<SourceFixture> ParseTeamPage(string html, TeamDto team, string clubName)
    {
        if (!team.IsOnJpl) throw new FormatException($"{team.DisplayName} has no JPL ids.");
        var ourTeamId = team.JplTeamId!.Trim();

        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        var fixtures = new List<SourceFixture>();
        var seen = new HashSet<string>();

        try
        {
            foreach (var table in doc.DocumentNode.SelectNodes("//table") ?? Enumerable.Empty<HtmlNode>())
            {
                var columns = Columns(table);
                if (columns is null) continue;

                foreach (var row in table.SelectNodes("./tbody/tr") ?? Enumerable.Empty<HtmlNode>())
                {
                    var cells = row.SelectNodes("./td");
                    if (cells is null || cells.Count < columns.Count) continue;
                    var fixture = ReadRow(cells, columns, ourTeamId, clubName, team);
                    // The same match can be on the page more than once (e.g. a mobile layout): keep it once.
                    if (fixture is not null && seen.Add(fixture.SourceFixtureId ?? Guid.NewGuid().ToString()))
                        fixtures.Add(fixture);
                }
            }
        }
        catch (Exception e) when (e is not FormatException)
        {
            throw new FormatException($"Couldn't read the JPL schedule for {team.DisplayName}: {e.Message}", e);
        }
        return fixtures;
    }

    private sealed record ColumnMap(int Match, int Time, int Home, int Away, int Location, int Division)
    {
        public int Count => new[] { Match, Time, Home, Away, Location, Division }.Max() + 1;
    }

    /// <summary>The match table's columns by heading, or null if this isn't a match table.</summary>
    private static ColumnMap? Columns(HtmlNode table)
    {
        var headings = table.SelectNodes("./thead/tr/th")?.Select(th => Text(th).ToLowerInvariant()).ToList();
        if (headings is null) return null;
        int Find(string heading) => headings.FindIndex(h => h == heading);
        var map = new ColumnMap(Find("match #"), Find("time"), Find("home team"), Find("away team"), Find("location"), Find("division"));
        return map is { Match: >= 0, Time: >= 0, Home: >= 0, Away: >= 0 } ? map : null;
    }

    private static SourceFixture? ReadRow(HtmlNodeCollection cells, ColumnMap columns, string ourTeamId, string clubName, TeamDto team)
    {
        var homeCell = cells[columns.Home];
        var awayCell = cells[columns.Away];
        bool weAreHomeTeam = LinksToTeam(homeCell, ourTeamId);
        if (!weAreHomeTeam && !LinksToTeam(awayCell, ourTeamId)) return null;     // not one of our team's matches

        var (date, status) = ReadTime(Text(cells[columns.Time]));
        var venue = columns.Location >= 0 ? Text(cells[columns.Location]) : "";
        bool isHome = venue.Length > 0
            ? venue.Contains(clubName, StringComparison.OrdinalIgnoreCase)
            : weAreHomeTeam;

        var matchNumber = Text(cells[columns.Match]);
        return new SourceFixture
        {
            TeamId = team.Id,
            SourceTeamName = Text(weAreHomeTeam ? homeCell : awayCell),
            Date = date,
            IsHome = isHome,
            Opponent = Text(weAreHomeTeam ? awayCell : homeCell),
            FixtureType = status.Contains("postpone", StringComparison.OrdinalIgnoreCase) ? FixtureType.Postponed
                : status.Contains("cancel", StringComparison.OrdinalIgnoreCase) ? FixtureType.Cancelled
                : FixtureType.League,
            Competition = columns.Division >= 0 ? Text(cells[columns.Division]) : "",
            SourceFixtureId = matchNumber.Length > 0 ? matchNumber : null,
            Status = status,
        };
    }

    private static bool LinksToTeam(HtmlNode cell, string teamId) =>
        cell.SelectNodes(".//a[@href]")?.Any(a =>
        {
            var match = TeamLink().Match(HtmlEntity.DeEntitize(a.GetAttributeValue("href", "")));
            return match.Success && match.Groups[1].Value == teamId;
        }) ?? false;

    /// <summary>
    /// "Oct 17, 2026 1:40 PM BST Regional Play Off" → (17 Oct 2026, "Regional Play Off"). The kick-off time isn't kept
    /// (fixtures have no time), and "Scheduled" is just the normal state, so it's not a note. A cell with no date at all
    /// gives a null date (to be confirmed) with its text as the note.
    /// </summary>
    public static (DateOnly? Date, string Status) ReadTime(string text)
    {
        var match = TimeCell().Match(text);
        if (!match.Success) return (null, text);
        if (!DateOnly.TryParseExact(match.Groups["date"].Value, ["MMM d, yyyy", "MMM dd, yyyy"], Invariant, DateTimeStyles.None, out var date))
            throw new FormatException($"Unexpected date \"{text}\".");
        var status = match.Groups["status"].Value.Trim();
        return (date, status.Equals("Scheduled", StringComparison.OrdinalIgnoreCase) ? "" : status);
    }

    /// <summary>
    /// A node's text with entities decoded and runs of whitespace made single spaces. Its pieces are joined with a
    /// space, so "Oct 17, 2026&lt;div&gt;1:40 PM&lt;/div&gt;" reads as "Oct 17, 2026 1:40 PM" even with no whitespace between.
    /// </summary>
    private static string Text(HtmlNode node) =>
        Whitespace().Replace(string.Join(" ", node.DescendantsAndSelf()
            .Where(n => n.NodeType == HtmlNodeType.Text)
            .Select(n => HtmlEntity.DeEntitize(n.InnerText))), " ").Trim();

    [GeneratedRegex(@"^(?<date>[A-Z][a-z]{2} \d{1,2}, \d{4})(?:\s+\d{1,2}:\d{2}\s*[AP]M(?:\s+[A-Z]{2,5}\b)?)?\s*(?<status>.*)$")]
    private static partial Regex TimeCell();

    [GeneratedRegex(@"[?&]team=(\d+)(?:&|$)")]
    private static partial Regex TeamLink();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
