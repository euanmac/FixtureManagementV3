using FixtureManagement.Shared.Allocation;

namespace FixtureManagement.Shared.Services;

/// <summary>
/// The pitch allocation settings (Settings → Pitch allocation): general options, every pitch, and the age group,
/// league and team rules that have been set. Reading is for any signed-in user (Gameweek's "Allocate this week"
/// needs them); saving is for admins.
/// </summary>
public interface IAllocationSettingsService
{
    /// <summary>The settings, with a <see cref="PitchRule"/> for every pitch (in display order) and team rules only
    /// for teams with an override.</summary>
    Task<AllocationSettings> GetSettingsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces all the settings with these: pitches not listed go back to the defaults, and age groups, leagues and
    /// teams not listed lose their rules. Invalid (with field errors such as "AgeGroups[2].Duration") if a value is
    /// out of range or names a pitch / team that doesn't exist.
    /// </summary>
    Task<ServiceResult> SaveSettingsAsync(AllocationSettings settings, CancellationToken cancellationToken = default);
}
