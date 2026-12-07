using FixtureManagement.Server.Models;
using FixtureManagement.Shared.Allocation;
using FixtureManagement.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace FixtureManagement.Server.Services;

/// <summary>
/// IAllocationSettingsService backed by the database: the AllocationOptions row, the Pitch and Team allocation
/// columns, and the AgeGroupAllocationRule / LeagueAllocationRule tables.
/// </summary>
public class EfAllocationSettingsService(IDbContextFactory<AppDBContext> dbFactory) : IAllocationSettingsService
{
    public const int MaxGamesAtOnce = 16;
    public const int MaxGamesSideBySide = 8;
    public static readonly TimeSpan MinDuration = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MaxDuration = TimeSpan.FromHours(5);
    public static readonly TimeSpan MaxChangeover = TimeSpan.FromHours(2);
    public static readonly TimeSpan MaxSunsetMargin = TimeSpan.FromHours(3);

    public async Task<AllocationSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var options = await db.AllocationOptions.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        var pitches = await db.Pitch.AsNoTracking().OrderBy(p => p.DisplayOrder).ThenBy(p => p.Name).ToListAsync(cancellationToken);
        var ageGroups = await db.AgeGroupAllocationRule.AsNoTracking().ToListAsync(cancellationToken);
        var leagues = await db.LeagueAllocationRule.AsNoTracking().ToListAsync(cancellationToken);
        var teams = await db.Team.AsNoTracking()
            .Where(t => t.AllocationPitchId != null || t.AllocationKickOff != null || t.AllocationFormatSize != null || t.AutoAllocate != null)
            .ToListAsync(cancellationToken);

        var defaults = new AllocationSettings();
        return new AllocationSettings
        {
            DayStart = options?.DayStart ?? defaults.DayStart,
            ChangeoverGap = options is null ? defaults.ChangeoverGap : TimeSpan.FromMinutes(options.ChangeoverMinutes),
            SunsetMargin = options is null ? defaults.SunsetMargin : TimeSpan.FromMinutes(options.SunsetMarginMinutes),
            Latitude = options?.Latitude ?? defaults.Latitude,
            Longitude = options?.Longitude ?? defaults.Longitude,
            Pitches = [.. pitches.Select(ToRule)],
            AgeGroups = [.. ageGroups.OrderBy(r => r.AgeGroup).Select(ToRule)],
            Leagues = [.. leagues.OrderBy(r => r.League).Select(ToRule)],
            Teams = [.. teams.OrderBy(t => t.AgeGroup).ThenBy(t => t.Name).Select(ToRule)],
        };
    }

    public async Task<ServiceResult> SaveSettingsAsync(AllocationSettings settings, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var pitches = await db.Pitch.ToListAsync(cancellationToken);
        var teams = await db.Team.ToListAsync(cancellationToken);

        var errors = Validate(settings, pitches.Select(p => p.Id).ToHashSet(), teams.Select(t => t.Id).ToHashSet());
        if (errors.Count > 0)
            return new ServiceResult { Status = ServiceStatus.Invalid, Errors = errors };

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var options = await db.AllocationOptions.FirstOrDefaultAsync(cancellationToken);
        if (options is null)
        {
            options = new AllocationOptions();
            db.AllocationOptions.Add(options);
        }
        options.DayStart = settings.DayStart;
        options.ChangeoverMinutes = (int)Math.Round(settings.ChangeoverGap.TotalMinutes);
        options.SunsetMarginMinutes = (int)Math.Round(settings.SunsetMargin.TotalMinutes);
        options.Latitude = settings.Latitude;
        options.Longitude = settings.Longitude;

        var pitchRules = settings.Pitches.ToDictionary(p => p.PitchId);
        foreach (var pitch in pitches)
            Apply(pitch, pitchRules.GetValueOrDefault(pitch.Id) ?? new PitchRule { PitchId = pitch.Id });

        var teamRules = settings.Teams.ToDictionary(t => t.TeamId);
        foreach (var team in teams)
            Apply(team, teamRules.GetValueOrDefault(team.Id) ?? new TeamRule { TeamId = team.Id });

        db.AgeGroupAllocationRule.RemoveRange(await db.AgeGroupAllocationRule.ToListAsync(cancellationToken));
        db.LeagueAllocationRule.RemoveRange(await db.LeagueAllocationRule.ToListAsync(cancellationToken));
        await db.SaveChangesAsync(cancellationToken);   // removes first, so re-adding the same keys doesn't clash

        db.AgeGroupAllocationRule.AddRange(settings.AgeGroups.Select(r => new AgeGroupAllocationRule
        {
            AgeGroup = r.AgeGroup,
            PitchIds = [.. r.Pitches],
            DurationMinutes = (int)Math.Round(r.Duration.TotalMinutes),
            FormatSize = r.Format?.Size,
            FormatGames = r.Format?.Games,
        }));
        db.LeagueAllocationRule.AddRange(settings.Leagues.Select(r => new LeagueAllocationRule
        {
            League = r.League, AutoAllocate = r.AutoAllocate, EarliestKickOff = r.EarliestKickOff, LatestKickOff = r.LatestKickOff,
        }));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ServiceResult.Success();
    }

    // ---------- entity ↔ rule ----------

    private static PitchRule ToRule(Pitch pitch)
    {
        var gamesAtOnce = new Dictionary<TeamSize, int>();
        void Add(TeamSize size, int? games)
        {
            if (games is not null && games.Value > 0) gamesAtOnce[size] = games.Value;
        }
        Add(TeamSize._3v3, pitch.Games3v3);
        Add(TeamSize._5v5, pitch.Games5v5);
        Add(TeamSize._7v7, pitch.Games7v7);
        Add(TeamSize._9v9, pitch.Games9v9);
        Add(TeamSize._11v11, pitch.Games11v11);
        return new PitchRule { PitchId = pitch.Id, Name = pitch.Name, CanAllocate = pitch.CanAllocate, Floodlit = pitch.Floodlit, GamesAtOnce = gamesAtOnce };
    }

    private static void Apply(Pitch pitch, PitchRule rule)
    {
        int? Games(TeamSize size) => rule.GamesAtOnce.TryGetValue(size, out var games) && games > 0 ? games : null;
        pitch.CanAllocate = rule.CanAllocate;
        pitch.Floodlit = rule.Floodlit;
        pitch.Games3v3 = Games(TeamSize._3v3);
        pitch.Games5v5 = Games(TeamSize._5v5);
        pitch.Games7v7 = Games(TeamSize._7v7);
        pitch.Games9v9 = Games(TeamSize._9v9);
        pitch.Games11v11 = Games(TeamSize._11v11);
    }

    private static TeamRule ToRule(Team team) => new()
    {
        TeamId = team.Id,
        PitchId = team.AllocationPitchId,
        KickOff = team.AllocationKickOff,
        Format = Format(team.AllocationFormatSize, team.AllocationFormatGames),
        AutoAllocate = team.AutoAllocate,
    };

    private static void Apply(Team team, TeamRule rule)
    {
        team.AllocationPitchId = rule.PitchId;
        team.AllocationKickOff = rule.KickOff;
        team.AllocationFormatSize = rule.Format?.Size;
        team.AllocationFormatGames = rule.Format?.Games;
        team.AutoAllocate = rule.AutoAllocate;
    }

    private static AgeGroupRule ToRule(AgeGroupAllocationRule rule) => new()
    {
        AgeGroup = rule.AgeGroup,
        Pitches = [.. rule.PitchIds],
        Duration = TimeSpan.FromMinutes(rule.DurationMinutes),
        Format = Format(rule.FormatSize, rule.FormatGames),
    };

    private static LeagueRule ToRule(LeagueAllocationRule rule) => new()
    {
        League = rule.League, AutoAllocate = rule.AutoAllocate, EarliestKickOff = rule.EarliestKickOff, LatestKickOff = rule.LatestKickOff,
    };

    private static MatchFormat? Format(TeamSize? size, int? games) =>
        size is null ? null : new MatchFormat(size.Value, games ?? 1);

    // ---------- validation ----------

    /// <summary>Field errors keyed like "AgeGroups[2].Duration"; empty if the settings can be saved.</summary>
    public static Dictionary<string, string[]> Validate(AllocationSettings settings, IReadOnlySet<Guid> pitchIds, IReadOnlySet<Guid> teamIds)
    {
        var errors = new Dictionary<string, List<string>>();
        void Error(string field, string message)
        {
            if (!errors.TryGetValue(field, out var list)) errors[field] = list = [];
            list.Add(message);
        }
        void CheckFormat(string prefix, MatchFormat? format)
        {
            if (format is not null && format.Games is < 1 or > MaxGamesSideBySide)
                Error($"{prefix}.Format", $"Games side by side must be between 1 and {MaxGamesSideBySide}.");
        }

        if (settings.ChangeoverGap < TimeSpan.Zero || settings.ChangeoverGap > MaxChangeover)
            Error(nameof(settings.ChangeoverGap), $"Changeover must be between 0 and {MaxChangeover.TotalMinutes} minutes.");
        if (settings.SunsetMargin < TimeSpan.Zero || settings.SunsetMargin > MaxSunsetMargin)
            Error(nameof(settings.SunsetMargin), $"Sunset margin must be between 0 and {MaxSunsetMargin.TotalMinutes} minutes.");
        if (settings.Latitude is < -90 or > 90 || double.IsNaN(settings.Latitude))
            Error(nameof(settings.Latitude), "Latitude must be between -90 and 90.");
        if (settings.Longitude is < -180 or > 180 || double.IsNaN(settings.Longitude))
            Error(nameof(settings.Longitude), "Longitude must be between -180 and 180.");

        for (var i = 0; i < settings.Pitches.Count; i++)
        {
            var pitch = settings.Pitches[i];
            var prefix = $"{nameof(settings.Pitches)}[{i}]";
            if (!pitchIds.Contains(pitch.PitchId))
                Error($"{prefix}.PitchId", "Pitch not found.");
            else if (settings.Pitches.Take(i).Any(p => p.PitchId == pitch.PitchId))
                Error($"{prefix}.PitchId", "Pitch listed twice.");
            if (pitch.GamesAtOnce.Values.Any(n => n is < 0 or > MaxGamesAtOnce))
                Error($"{prefix}.GamesAtOnce", $"Games at once must be between 0 and {MaxGamesAtOnce}.");
        }

        for (var i = 0; i < settings.AgeGroups.Count; i++)
        {
            var rule = settings.AgeGroups[i];
            var prefix = $"{nameof(settings.AgeGroups)}[{i}]";
            if (settings.AgeGroups.Take(i).Any(r => r.AgeGroup == rule.AgeGroup))
                Error($"{prefix}.AgeGroup", "Age group listed twice.");
            if (rule.Duration < MinDuration || rule.Duration > MaxDuration)
                Error($"{prefix}.Duration", $"Duration must be between {MinDuration.TotalMinutes} and {MaxDuration.TotalMinutes} minutes.");
            if (rule.Pitches.Any(id => !pitchIds.Contains(id)))
                Error($"{prefix}.Pitches", "Pitch not found.");
            if (rule.Pitches.Distinct().Count() != rule.Pitches.Count)
                Error($"{prefix}.Pitches", "A pitch can only have one preference.");
            CheckFormat(prefix, rule.Format);
        }

        for (var i = 0; i < settings.Leagues.Count; i++)
        {
            var rule = settings.Leagues[i];
            var prefix = $"{nameof(settings.Leagues)}[{i}]";
            if (settings.Leagues.Take(i).Any(r => r.League == rule.League))
                Error($"{prefix}.League", "League listed twice.");
            if (rule.EarliestKickOff is not null && rule.LatestKickOff is not null && rule.EarliestKickOff > rule.LatestKickOff)
                Error($"{prefix}.LatestKickOff", "Latest kick-off can't be before the earliest.");
        }

        for (var i = 0; i < settings.Teams.Count; i++)
        {
            var rule = settings.Teams[i];
            var prefix = $"{nameof(settings.Teams)}[{i}]";
            if (!teamIds.Contains(rule.TeamId))
                Error($"{prefix}.TeamId", "Team not found.");
            else if (settings.Teams.Take(i).Any(t => t.TeamId == rule.TeamId))
                Error($"{prefix}.TeamId", "Team listed twice.");
            if (rule.PitchId is not null && !pitchIds.Contains(rule.PitchId.Value))
                Error($"{prefix}.PitchId", "Pitch not found.");
            CheckFormat(prefix, rule.Format);
        }

        return errors.ToDictionary(e => e.Key, e => e.Value.ToArray());
    }
}
