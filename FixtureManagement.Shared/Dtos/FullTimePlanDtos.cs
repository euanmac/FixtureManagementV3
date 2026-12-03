using FixtureManagement.Shared.Models;

namespace FixtureManagement.Shared.Dtos;

/// <summary>
/// What to fetch for the club: returned by GET /api/fulltime/plan (used by the browser extension). One page per
/// team: its JPL schedule (on GotSport) if it has both JPL ids, otherwise its FullTime team page if it has both FullTime ids.
/// Teams on neither aren't included.
/// </summary>
public record FullTimePlanDto
{
    /// <summary>The club's name as FullTime shows it, e.g. "Thame United".</summary>
    public string ClubName { get; init; } = "";
    public IReadOnlyList<FullTimePlanTeamDto> Teams { get; init; } = [];
}

public record FullTimePlanTeamDto
{
    public Guid TeamId { get; init; }
    public string DisplayName { get; init; } = "";
    public League League { get; init; }
    public string LeagueName { get; init; } = "";
    /// <summary>The team's division for this season on FullTime (stored as Team.FullTimeLeagueId).</summary>
    public string DivisionSeasonId { get; init; } = "";
    /// <summary>The team's id on FullTime.</summary>
    public string FullTimeTeamId { get; init; } = "";
    /// <summary>Where the page is: "FullTime" or "JPL" (then the two FullTime ids are empty).</summary>
    public string Site { get; init; } = "";
    /// <summary>The team's page on that site, to fetch and send back as it is.</summary>
    public string PageUrl { get; init; } = "";
}
