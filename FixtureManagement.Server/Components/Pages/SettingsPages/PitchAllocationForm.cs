using FixtureManagement.Shared;
using FixtureManagement.Shared.Allocation;
using FixtureManagement.Shared.Dtos;
using FixtureManagement.Shared.Models;

namespace FixtureManagement.Server.Components.Pages.SettingsPages;

/// <summary>
/// What the Pitch allocation settings page posts: one row per pitch, age group, league and team, so the whole page
/// is one static form. Converts to and from <see cref="AllocationSettings"/>; rows left at their defaults aren't saved.
/// Bool properties default to false because a static form doesn't post an unticked checkbox.
/// </summary>
public class PitchAllocationForm
{
    public TimeOnly DayStart { get; set; }
    public int ChangeoverMinutes { get; set; }
    public int SunsetMarginMinutes { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }

    public List<PitchRow> Pitches { get; set; } = [];
    public List<AgeGroupRow> AgeGroups { get; set; } = [];
    public List<LeagueRow> Leagues { get; set; } = [];
    public List<TeamRow> Teams { get; set; } = [];

    public class PitchRow
    {
        public Guid PitchId { get; set; }
        public bool CanAllocate { get; set; }
        public bool Floodlit { get; set; }
        public int? Games3v3 { get; set; }
        public int? Games5v5 { get; set; }
        public int? Games7v7 { get; set; }
        public int? Games9v9 { get; set; }
        public int? Games11v11 { get; set; }
    }

    public class AgeGroupRow
    {
        public AgeGroup AgeGroup { get; set; }
        /// <summary>Preference (1 = first choice) per pitch, in the same order as <see cref="Pitches"/>; blank = not used.</summary>
        public List<int?> Preferences { get; set; } = [];
        public int? DurationMinutes { get; set; }
        public TeamSize? FormatSize { get; set; }
        public int? FormatGames { get; set; }
    }

    public class LeagueRow
    {
        public League League { get; set; }
        /// <summary>Ticked = don't auto-allocate (so the unticked default, not posted, means "allocate").</summary>
        public bool ManualOnly { get; set; }
        public TimeOnly? EarliestKickOff { get; set; }
        public TimeOnly? LatestKickOff { get; set; }
    }

    public class TeamRow
    {
        public Guid TeamId { get; set; }
        /// <summary>The pitch's id, or "" for the age group's pitches. A string because an empty Guid? doesn't bind from a static form.</summary>
        public string PitchId { get; set; } = "";
        public TimeOnly? KickOff { get; set; }
        public TeamSize? FormatSize { get; set; }
        public int? FormatGames { get; set; }
        public Guid? PitchGuid => Guid.TryParse(PitchId, out var id) ? id : null;

        /// <summary>"" = use the league's setting, "yes", "no".</summary>
        public string AutoAllocate { get; set; } = "";

        public bool HasOverride =>
            PitchGuid is not null || KickOff is not null || FormatSize is not null || FormatGames is not null || AutoAllocate is "yes" or "no";
    }

    /// <summary>Age groups shown on the page (External teams aren't ours to allocate).</summary>
    public static readonly AgeGroup[] PageAgeGroups = [.. Enum.GetValues<AgeGroup>().Where(a => a != AgeGroup.External)];

    /// <summary>
    /// The form for these settings: a row for every pitch, age group, league and team. Where nothing is saved yet,
    /// age group pitches and durations and pitches' games at once come from <paramref name="history"/> (this season's
    /// allocations); <paramref name="suggested"/> says whether any were.
    /// </summary>
    public static PitchAllocationForm From(AllocationSettings settings, IReadOnlyList<TeamDto> teams, IReadOnlyList<FixtureDto> history,
        out bool suggested)
    {
        suggested = false;
        var gamesSeen = AllocationSuggestions.GamesAtOnce(history, settings.Pitches);
        var ageGroupRules = settings.AgeGroups.ToDictionary(a => a.AgeGroup);
        if (ageGroupRules.Count == 0)
        {
            ageGroupRules = AllocationSuggestions.AgeGroups(history, settings.Pitches).ToDictionary(a => a.AgeGroup);
            suggested |= ageGroupRules.Count > 0;
        }
        var leagueRules = settings.Leagues.ToDictionary(l => l.League);
        var teamRules = settings.Teams.ToDictionary(t => t.TeamId);

        var pitches = new List<PitchRow>();
        foreach (var pitch in settings.Pitches)
        {
            var games = pitch.GamesAtOnce;
            if (games.Count == 0 && gamesSeen.TryGetValue(pitch.PitchId, out var seen))
            {
                games = seen;
                suggested = true;
            }
            int? Games(TeamSize size) => games.TryGetValue(size, out var n) ? n : null;
            pitches.Add(new PitchRow
            {
                PitchId = pitch.PitchId, CanAllocate = pitch.CanAllocate, Floodlit = pitch.Floodlit,
                Games3v3 = Games(TeamSize._3v3), Games5v5 = Games(TeamSize._5v5), Games7v7 = Games(TeamSize._7v7), Games9v9 = Games(TeamSize._9v9), Games11v11 = Games(TeamSize._11v11),
            });
        }

        return new PitchAllocationForm
        {
            DayStart = settings.DayStart,
            ChangeoverMinutes = (int)settings.ChangeoverGap.TotalMinutes,
            SunsetMarginMinutes = (int)settings.SunsetMargin.TotalMinutes,
            Latitude = settings.Latitude,
            Longitude = settings.Longitude,
            Pitches = pitches,
            AgeGroups = [.. PageAgeGroups.Select(ageGroup =>
            {
                var rule = ageGroupRules.GetValueOrDefault(ageGroup);
                return new AgeGroupRow
                {
                    AgeGroup = ageGroup,
                    Preferences = [.. settings.Pitches.Select(p => Preference(rule, p.PitchId))],
                    DurationMinutes = rule is null ? null : (int)rule.Duration.TotalMinutes,
                    FormatSize = rule?.Format?.Size,
                    FormatGames = rule?.Format?.Games,
                };
            })],
            Leagues = [.. Enum.GetValues<League>().Select(league =>
            {
                var rule = leagueRules.GetValueOrDefault(league);
                return new LeagueRow
                {
                    League = league, ManualOnly = rule is not null && !rule.AutoAllocate,
                    EarliestKickOff = rule?.EarliestKickOff, LatestKickOff = rule?.LatestKickOff,
                };
            })],
            Teams = [.. teams.OrderBy(t => t.AgeGroup).ThenBy(t => t.DisplayName, StringComparer.Ordinal).Select(team =>
            {
                var rule = teamRules.GetValueOrDefault(team.Id);
                return new TeamRow
                {
                    TeamId = team.Id, PitchId = rule?.PitchId?.ToString() ?? "", KickOff = rule?.KickOff,
                    FormatSize = rule?.Format?.Size, FormatGames = rule?.Format?.Games,
                    AutoAllocate = rule?.AutoAllocate switch { true => "yes", false => "no", null => "" },
                };
            })],
        };
    }

    private static int? Preference(AgeGroupRule? rule, Guid pitchId)
    {
        if (rule is null) return null;
        var index = rule.Pitches.ToList().IndexOf(pitchId);
        return index < 0 ? null : index + 1;
    }

    /// <summary>
    /// The settings to save. <paramref name="pitchIds"/> is the pitch order the age group preferences were shown in;
    /// <paramref name="teamAgeGroups"/> gives each team's age group (for games side by side with a blank size).
    /// <paramref name="labels"/> names each saved row (e.g. "AgeGroups[0]" → "U9"), for showing the service's errors.
    /// A games number with a blank size means the usual size × that many: the age group's usual size, or for a team
    /// its age group's format size (else usual size).
    /// </summary>
    public AllocationSettings ToSettings(IReadOnlyList<Guid> pitchIds, IReadOnlyDictionary<Guid, AgeGroup> teamAgeGroups,
        out Dictionary<string, string> labels)
    {
        labels = [];
        var ageGroups = new List<AgeGroupRule>();
        foreach (var row in AgeGroups)
        {
            var pitches = row.Preferences
                .Select((preference, i) => (Preference: preference, Index: i))
                .Where(p => p.Preference is not null && p.Index < pitchIds.Count)
                .OrderBy(p => p.Preference).ThenBy(p => p.Index)
                .Select(p => pitchIds[p.Index])
                .ToList();
            if (pitches.Count == 0 && row.DurationMinutes is null && row.FormatSize is null && row.FormatGames is null) continue;
            labels[$"AgeGroups[{ageGroups.Count}]"] = row.AgeGroup.ToString();
            ageGroups.Add(new AgeGroupRule
            {
                AgeGroup = row.AgeGroup,
                Pitches = pitches,
                Duration = row.DurationMinutes is null ? AllocationSettings.DefaultDuration : TimeSpan.FromMinutes(row.DurationMinutes.Value),
                Format = Format(row.FormatSize ?? (row.FormatGames is null ? null : TeamRules.TeamSize(row.AgeGroup)), row.FormatGames),
            });
        }
        var ageGroupSizes = ageGroups.Where(a => a.Format is not null).ToDictionary(a => a.AgeGroup, a => a.Format!.Size);

        var leagues = new List<LeagueRule>();
        foreach (var row in Leagues.Where(l => l.ManualOnly || l.EarliestKickOff is not null || l.LatestKickOff is not null))
        {
            labels[$"Leagues[{leagues.Count}]"] = row.League.DisplayName();
            leagues.Add(new LeagueRule { League = row.League, AutoAllocate = !row.ManualOnly, EarliestKickOff = row.EarliestKickOff, LatestKickOff = row.LatestKickOff });
        }

        var teams = new List<TeamRule>();
        foreach (var row in Teams.Where(t => t.HasOverride))
        {
            var size = row.FormatSize;
            if (size is null && row.FormatGames is not null && teamAgeGroups.TryGetValue(row.TeamId, out var ageGroup))
                size = ageGroupSizes.TryGetValue(ageGroup, out var groupSize) ? groupSize : TeamRules.TeamSize(ageGroup);
            labels[$"Teams[{teams.Count}]"] = row.TeamId.ToString();
            teams.Add(new TeamRule
            {
                TeamId = row.TeamId, PitchId = row.PitchGuid, KickOff = row.KickOff, Format = Format(size, row.FormatGames),
                AutoAllocate = row.AutoAllocate switch { "yes" => true, "no" => false, _ => null },
            });
        }

        var pitchRules = new List<PitchRule>();
        foreach (var row in Pitches)
        {
            labels[$"Pitches[{pitchRules.Count}]"] = row.PitchId.ToString();
            var games = new Dictionary<TeamSize, int>();
            void Add(TeamSize size, int? n)
            {
                if (n is not null && n.Value > 0) games[size] = n.Value;
            }
            Add(TeamSize._3v3, row.Games3v3);
            Add(TeamSize._5v5, row.Games5v5);
            Add(TeamSize._7v7, row.Games7v7);
            Add(TeamSize._9v9, row.Games9v9);
            Add(TeamSize._11v11, row.Games11v11);
            pitchRules.Add(new PitchRule { PitchId = row.PitchId, CanAllocate = row.CanAllocate, Floodlit = row.Floodlit, GamesAtOnce = games });
        }

        return new AllocationSettings
        {
            DayStart = DayStart,
            ChangeoverGap = TimeSpan.FromMinutes(ChangeoverMinutes),
            SunsetMargin = TimeSpan.FromMinutes(SunsetMarginMinutes),
            Latitude = Latitude,
            Longitude = Longitude,
            Pitches = pitchRules,
            AgeGroups = ageGroups,
            Leagues = leagues,
            Teams = teams,
        };
    }

    private static MatchFormat? Format(TeamSize? size, int? games) => size is null ? null : new MatchFormat(size.Value, games ?? 1);
}
