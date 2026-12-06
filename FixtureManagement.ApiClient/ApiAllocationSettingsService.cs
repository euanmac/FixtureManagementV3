using System.Net.Http.Json;
using FixtureManagement.Shared.Allocation;
using FixtureManagement.Shared.Services;

namespace FixtureManagement.ApiClient;

/// <summary>IAllocationSettingsService over /api/allocation/settings. Saving needs an admin (403 otherwise).</summary>
public sealed class ApiAllocationSettingsService(HttpClient http) : IAllocationSettingsService
{
    public async Task<AllocationSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync("api/allocation/settings", cancellationToken);
        return await ApiResponses.ReadAsync<AllocationSettings>(response, cancellationToken);
    }

    public async Task<ServiceResult> SaveSettingsAsync(AllocationSettings settings, CancellationToken cancellationToken = default)
    {
        using var response = await http.PutAsJsonAsync("api/allocation/settings", settings, ApiResponses.Json, cancellationToken);
        return await ApiResponses.ToResultAsync(response, cancellationToken);
    }
}
