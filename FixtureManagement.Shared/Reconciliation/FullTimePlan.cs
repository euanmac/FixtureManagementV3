using FixtureManagement.Shared.Dtos;
using FixtureManagement.Shared.Models;

namespace FixtureManagement.Shared.Reconciliation;

/// <summary>
/// Works out which team pages to fetch for the club: a JPL schedule page (on GotSport) for a team with both JPL ids (Junior
/// Premier League), otherwise a FullTime team page for a team with both FullTime ids. Pure.
/// </summary>
public static class FullTimePlan
{
    public const string FullTimeSite = "FullTime", JplSite = "JPL";

    public static FullTimePlanDto Build(IEnumerable<TeamDto> teams, string clubName) => new()
    {
        ClubName = clubName,
        // The rest genuinely aren't on either site and are ignored.
        Teams = teams
            .Where(t => t.IsOnJpl
                || (!string.IsNullOrWhiteSpace(t.FullTimeLeagueId) && !string.IsNullOrWhiteSpace(t.FullTimeTeamId)))
            .OrderBy(t => t.League.DisplayName())
            .ThenBy(t => t.DisplayName)
            .Select(t =>
            {
                if (t.IsOnJpl)
                    return new FullTimePlanTeamDto
                    {
                        TeamId = t.Id,
                        DisplayName = t.DisplayName,
                        League = t.League,
                        LeagueName = t.League.DisplayName(),
                        Site = JplSite,
                        PageUrl = t.JplScheduleURL,
                    };

                var divisionSeason = t.FullTimeLeagueId!.Trim();
                var teamId = t.FullTimeTeamId!.Trim();
                return new FullTimePlanTeamDto
                {
                    TeamId = t.Id,
                    DisplayName = t.DisplayName,
                    League = t.League,
                    LeagueName = t.League.DisplayName(),
                    DivisionSeasonId = divisionSeason,
                    FullTimeTeamId = teamId,
                    Site = FullTimeSite,
                    PageUrl = TeamRules.FixtureURL(divisionSeason, teamId),
                };
            })
            .ToList(),
    };
}
