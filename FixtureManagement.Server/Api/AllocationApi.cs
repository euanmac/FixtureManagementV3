using FixtureManagement.Shared.Allocation;
using FixtureManagement.Shared.Services;

public static class AllocationApi
{
    /// <summary>/api/allocation/settings – read by any signed-in user (Gameweek allocates with them), saved by admins.</summary>
    public static void MapAllocationEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/allocation")
            .WithTags("Allocation")
            .RequireAuthorization();

        group.MapGet("/settings", async (IAllocationSettingsService allocation, CancellationToken ct) =>
            Results.Ok(await allocation.GetSettingsAsync(ct)));

        group.MapPut("/settings", async (AllocationSettings settings, IAllocationSettingsService allocation, CancellationToken ct) =>
        {
            var result = await allocation.SaveSettingsAsync(settings, ct);
            return result.Succeeded ? Results.NoContent() : ApiResults.Failure(result);
        })
            .RequireAuthorization(policy => policy.RequireRole("Admin"));
    }
}
