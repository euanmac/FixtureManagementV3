using System.Security.Cryptography;
using FixtureManagement.Server.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FixtureManagement.Server.Services;

/// <summary>One login as the Users page shows it.</summary>
public sealed record UserSummary(string Id, string Email, bool IsAdmin, bool IsLocked, bool EmailConfirmed);

/// <summary>
/// The outcome of a Users page action. <see cref="Password"/> is set when the action chose or set a password,
/// so the page can show it once (it's never stored anywhere readable).
/// </summary>
public sealed record UserAdminResult(bool Succeeded, IReadOnlyList<string> Errors, string? Password = null, string? UserId = null)
{
    public bool NotFound { get; private init; }

    public static UserAdminResult Ok(string? userId = null, string? password = null) => new(true, [], password, userId);
    public static UserAdminResult Fail(params string[] errors) => new(false, errors);
    public static UserAdminResult Missing() => new(false, ["That user no longer exists."]) { NotFound = true };
    public static UserAdminResult From(IdentityResult result) =>
        result.Succeeded ? Ok() : new(false, result.Errors.Select(e => e.Description).ToList());
}

/// <summary>
/// Admin-only management of website logins (self-registration is closed): add users with a password,
/// set a new password, make/remove Admin, lock/unlock and delete. Admins can't remove their own Admin role,
/// lock or delete themselves, so there's always at least the current admin left.
/// </summary>
public sealed class UserAdminService(UserManager<ApplicationUser> users, RoleManager<IdentityRole> roles, TimeProvider time)
{
    public const string AdminRole = "Admin";

    /// <summary>The signed-in user's id, for the "not yourself" checks.</summary>
    public string? CurrentUserId(System.Security.Claims.ClaimsPrincipal principal) => users.GetUserId(principal);

    public async Task<List<UserSummary>> ListAsync()
    {
        var all = await users.Users.OrderBy(u => u.Email).ToListAsync();
        var admins = (await users.GetUsersInRoleAsync(AdminRole)).Select(u => u.Id).ToHashSet();
        return all.Select(u => Summarise(u, admins.Contains(u.Id))).ToList();
    }

    public async Task<UserSummary?> GetAsync(string? id)
    {
        var user = await FindAsync(id);
        return user is null ? null : Summarise(user, await users.IsInRoleAsync(user, AdminRole));
    }

    /// <summary>Adds a confirmed login. A blank password means "make one up"; the password used is returned.</summary>
    public async Task<UserAdminResult> CreateAsync(string email, string? password, bool isAdmin)
    {
        email = email.Trim();
        if (await users.FindByEmailAsync(email) is not null)
            return UserAdminResult.Fail($"There is already a login for {email}.");

        password = string.IsNullOrWhiteSpace(password) ? GeneratePassword() : password;
        // Confirmed straight away: the admin vouches for the address, and no confirmation email can be sent.
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded)
            return UserAdminResult.From(created);

        if (isAdmin)
        {
            var admin = await AddToAdminAsync(user);
            if (!admin.Succeeded)
                return admin;
        }
        return UserAdminResult.Ok(user.Id, password);
    }

    /// <summary>
    /// Replaces the user's password (blank = make one up) and returns it. Also confirms the account and clears
    /// failed-login lockouts, so it's the way to get someone signed in again. Signs them out elsewhere.
    /// </summary>
    public async Task<UserAdminResult> SetPasswordAsync(string? id, string? password)
    {
        var user = await FindAsync(id);
        if (user is null)
            return UserAdminResult.Missing();

        password = string.IsNullOrWhiteSpace(password) ? GeneratePassword() : password;
        // A reset token lets us replace the password without knowing the old one; it also updates the security
        // stamp, which ends the user's other sessions and refresh tokens.
        var token = await users.GeneratePasswordResetTokenAsync(user);
        var reset = await users.ResetPasswordAsync(user, token, password);
        if (!reset.Succeeded)
            return UserAdminResult.From(reset);

        if (!user.EmailConfirmed)
        {
            user.EmailConfirmed = true;
            await users.UpdateAsync(user);
        }
        await users.ResetAccessFailedCountAsync(user);
        return UserAdminResult.Ok(user.Id, password);
    }

    public async Task<UserAdminResult> SetAdminAsync(string? id, bool isAdmin, string? currentUserId)
    {
        var user = await FindAsync(id);
        if (user is null)
            return UserAdminResult.Missing();
        if (!isAdmin && user.Id == currentUserId)
            return UserAdminResult.Fail("You can't remove your own Admin role – ask another admin.");

        if (isAdmin == await users.IsInRoleAsync(user, AdminRole))
            return UserAdminResult.Ok(user.Id);
        return isAdmin ? await AddToAdminAsync(user) : UserAdminResult.From(await users.RemoveFromRoleAsync(user, AdminRole));
    }

    /// <summary>Locked users can't sign in, and their existing sign-ins end (cookies within ~30 minutes,
    /// app/extension refresh tokens straight away; an already-issued access token runs out within an hour).</summary>
    public async Task<UserAdminResult> SetLockedAsync(string? id, bool locked, string? currentUserId)
    {
        var user = await FindAsync(id);
        if (user is null)
            return UserAdminResult.Missing();
        if (locked && user.Id == currentUserId)
            return UserAdminResult.Fail("You can't lock your own login.");

        if (locked)
        {
            var enabled = await users.SetLockoutEnabledAsync(user, true);
            if (!enabled.Succeeded)
                return UserAdminResult.From(enabled);
            var end = await users.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue);
            if (!end.Succeeded)
                return UserAdminResult.From(end);
            return UserAdminResult.From(await users.UpdateSecurityStampAsync(user));
        }

        var cleared = await users.SetLockoutEndDateAsync(user, null);
        if (!cleared.Succeeded)
            return UserAdminResult.From(cleared);
        return UserAdminResult.From(await users.ResetAccessFailedCountAsync(user));
    }

    /// <summary>Deletes the login. Things they did stay as they were (e.g. Review decisions keep their email).</summary>
    public async Task<UserAdminResult> DeleteAsync(string? id, string? currentUserId)
    {
        var user = await FindAsync(id);
        if (user is null)
            return UserAdminResult.Missing();
        if (user.Id == currentUserId)
            return UserAdminResult.Fail("You can't delete your own login.");
        return UserAdminResult.From(await users.DeleteAsync(user));
    }

    /// <summary>
    /// A password that's easy to read out or type, e.g. "Hkmp-4829-tqwz": meets Identity's default rules
    /// (upper, lower, digit, symbol, 6+ chars) and leaves out look-alike letters (i, l, o).
    /// </summary>
    public static string GeneratePassword()
    {
        const string letters = "abcdefghjkmnpqrstuvwxyz";
        string Pick(string from, int count) =>
            new(Enumerable.Range(0, count).Select(_ => from[RandomNumberGenerator.GetInt32(from.Length)]).ToArray());

        var first = Pick(letters, 4);
        return $"{char.ToUpperInvariant(first[0])}{first[1..]}-{Pick("0123456789", 4)}-{Pick(letters, 4)}";
    }

    private async Task<ApplicationUser?> FindAsync(string? id) =>
        string.IsNullOrEmpty(id) ? null : await users.FindByIdAsync(id);

    private async Task<UserAdminResult> AddToAdminAsync(ApplicationUser user)
    {
        // A new site's database may not have the role yet.
        if (!await roles.RoleExistsAsync(AdminRole))
        {
            var role = await roles.CreateAsync(new IdentityRole(AdminRole));
            if (!role.Succeeded)
                return UserAdminResult.From(role);
        }
        var added = await users.AddToRoleAsync(user, AdminRole);
        return added.Succeeded ? UserAdminResult.Ok(user.Id) : UserAdminResult.From(added);
    }

    private UserSummary Summarise(ApplicationUser user, bool isAdmin) => new(
        user.Id,
        user.Email ?? user.UserName ?? "",
        isAdmin,
        user.LockoutEnd is not null && user.LockoutEnd.Value > time.GetUtcNow(),
        user.EmailConfirmed);
}
