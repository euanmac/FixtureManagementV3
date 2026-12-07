using FixtureManagement.Shared.Dtos;
using FixtureManagement.Shared.Models;

namespace FixtureManagement.Shared.Allocation;

/// <summary>How a fixture is played: the match size and how many games side by side (e.g. U8s: 5v5 × 2).</summary>
public record MatchFormat(TeamSize Size, int Games = 1)
{
    public override string ToString() => Games == 1 ? SizeName(Size) : $"{SizeName(Size)} × {Games}";

    public static string SizeName(TeamSize size) => size.ToString().TrimStart('_');
}

/// <summary>A pitch, as the allocator sees it.</summary>
public record PitchRule
{
    public required Guid PitchId { get; init; }
    public string Name { get; init; } = "";

    /// <summary>False for pitches never allocated automatically (e.g. the Stadium).</summary>
    public bool CanAllocate { get; init; } = true;

    /// <summary>How many games of each size fit on the pitch at once (Large 3G: 5v5 → 4, 7v7 → 2, 9v9 → 1).
    /// A size that isn't listed can't be played there. Different sizes can share: each game takes 1/n of the pitch.</summary>
    public IReadOnlyDictionary<TeamSize, int> GamesAtOnce { get; init; } = new Dictionary<TeamSize, int>();

    /// <summary>Without floodlights, games must finish by sunset (less <see cref="AllocationSettings.SunsetMargin"/>).</summary>
    public bool Floodlit { get; init; }
}

/// <summary>Settings for one age group: its pitches in order of preference, how long its games take, its format.</summary>
public record AgeGroupRule
{
    public required AgeGroup AgeGroup { get; init; }
    public IReadOnlyList<Guid> Pitches { get; init; } = [];
    public TimeSpan Duration { get; init; } = AllocationSettings.DefaultDuration;

    /// <summary>Null = the usual size for the age group (<see cref="TeamRules.TeamSize"/>), one game.</summary>
    public MatchFormat? Format { get; init; }
}

public record LeagueRule
{
    public required League League { get; init; }
    public bool AutoAllocate { get; init; } = true;

    /// <summary>No kick-off before this (nor before the day start). Null = from the day start.</summary>
    public TimeOnly? EarliestKickOff { get; init; }

    /// <summary>No kick-off after this. Null = no limit (other than the pitch's).</summary>
    public TimeOnly? LatestKickOff { get; init; }

    /// <summary>Earliest = latest: every game in the league kicks off then.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public TimeOnly? FixedKickOff => EarliestKickOff is not null && EarliestKickOff == LatestKickOff ? EarliestKickOff : null;
}

/// <summary>A team's own settings. Each null value means "use the age group's / league's".</summary>
public record TeamRule
{
    public required Guid TeamId { get; init; }

    /// <summary>Always this pitch – if it's full the fixture isn't allocated (no fallback to the age group's pitches).</summary>
    public Guid? PitchId { get; init; }
    public TimeOnly? KickOff { get; init; }
    public MatchFormat? Format { get; init; }
    public bool? AutoAllocate { get; init; }
}

public record AllocationSettings
{
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromMinutes(90);

    /// <summary>Each pitch fills back to back from this time.</summary>
    public TimeOnly DayStart { get; init; } = new(9, 30);

    /// <summary>Time between one game finishing and the next starting on the same part of a pitch.</summary>
    public TimeSpan ChangeoverGap { get; init; } = TimeSpan.Zero;

    /// <summary>Games on a pitch without floodlights finish this long before sunset.</summary>
    public TimeSpan SunsetMargin { get; init; } = TimeSpan.Zero;

    /// <summary>Where the pitches are, for sunset times (default: Thame).</summary>
    public double Latitude { get; init; } = DefaultLatitude;
    public double Longitude { get; init; } = DefaultLongitude;

    public const double DefaultLatitude = 51.745;
    public const double DefaultLongitude = -0.977;

    public IReadOnlyList<PitchRule> Pitches { get; init; } = [];
    public IReadOnlyList<AgeGroupRule> AgeGroups { get; init; } = [];
    public IReadOnlyList<LeagueRule> Leagues { get; init; } = [];
    public IReadOnlyList<TeamRule> Teams { get; init; } = [];
}

public record AllocationInput
{
    /// <summary>Every fixture on the days being allocated. Those already allocated stay where they are and take up room;
    /// home fixtures without an allocation are allocated. Each needs its <see cref="FixtureDto.Team"/>.</summary>
    public required IReadOnlyList<FixtureDto> Fixtures { get; init; }

    /// <summary>Bookings that may fall on those days. A recurring booking repeats weekly between its start and end
    /// dates, at its start and end times (as on the calendar).</summary>
    public IReadOnlyList<BookingDto> Bookings { get; init; } = [];

    /// <summary>Earlier fixtures, for rotating kick-off times. Only this season's confirmed allocations count.</summary>
    public IReadOnlyList<FixtureDto> History { get; init; } = [];

    public required AllocationSettings Settings { get; init; }
}

public record ProposedAllocation(Guid FixtureId, Guid PitchId, string PitchName, TimeOnly Start, TimeSpan Duration);

public record UnallocatedFixture(Guid FixtureId, string Reason);

/// <summary>Something wrong with an allocation already made (by hand or earlier): e.g. a clash or the wrong pitch.</summary>
public record AllocationProblem(Guid FixtureId, string Problem);

public record AllocationResult(
    IReadOnlyList<ProposedAllocation> Allocated,
    IReadOnlyList<UnallocatedFixture> NotAllocated,
    IReadOnlyList<Guid> Skipped)
{
    public static readonly AllocationResult Empty = new([], [], []);

    public AllocationResult Concat(AllocationResult other) =>
        new([.. Allocated, .. other.Allocated], [.. NotAllocated, .. other.NotAllocated], [.. Skipped, .. other.Skipped]);
}
