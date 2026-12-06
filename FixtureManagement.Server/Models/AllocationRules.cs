using FixtureManagement.Shared.Models;

namespace FixtureManagement.Server.Models;

// Pitch allocation settings that have no table of their own to live in (pitch and team settings are columns on
// Pitch and Team). Tables added by SchemaUpgrade.

/// <summary>The general settings: a single row, Id 1.</summary>
public class AllocationOptions
{
    public const int SingleId = 1;

    public int Id { get; set; } = SingleId;
    /// <summary>Each pitch fills back to back from this time.</summary>
    public TimeOnly DayStart { get; set; }
    public int ChangeoverMinutes { get; set; }
    /// <summary>Unlit pitches finish this many minutes before sunset.</summary>
    public int SunsetMarginMinutes { get; set; }
    /// <summary>Where the pitches are, for sunset times.</summary>
    public double Latitude { get; set; }
    public double Longitude { get; set; }
}

/// <summary>One age group's pitches (in order of preference), game length and match format.</summary>
public class AgeGroupAllocationRule
{
    /// <summary>Stored as the enum's number, like Team.AgeGroup.</summary>
    public AgeGroup AgeGroup { get; set; }
    /// <summary>JSON list (an EF primitive collection); order = preference.</summary>
    public List<Guid> PitchIds { get; set; } = [];
    public int DurationMinutes { get; set; }
    /// <summary>Null = the age group's usual size, one game.</summary>
    public TeamSize? FormatSize { get; set; }
    public int? FormatGames { get; set; }
}

/// <summary>One league's settings, keyed by the League enum's number (leagues have no table).</summary>
public class LeagueAllocationRule
{
    public League League { get; set; }
    public bool AutoAllocate { get; set; } = true;
    public TimeOnly? EarliestKickOff { get; set; }
    public TimeOnly? LatestKickOff { get; set; }
}
