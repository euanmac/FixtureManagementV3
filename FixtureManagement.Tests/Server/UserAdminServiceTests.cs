using FixtureManagement.Server.Data;
using FixtureManagement.Server.Services;
using FixtureManagement.Tests.Api;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace FixtureManagement.Tests.Server;

/// <summary>UserAdminService against the real Identity stores (the in-memory site's temp database).</summary>
public class UserAdminServiceTests(TestWebApplicationFactory factory) : IClassFixture<TestWebApplicationFactory>
{
    private const string Password = "Good-Passw0rd!";

    private (UserAdminService Admin, UserManager<ApplicationUser> Users, IServiceScope Scope) Services()
    {
        var scope = factory.Services.CreateScope();
        return (scope.ServiceProvider.GetRequiredService<UserAdminService>(),
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(), scope);
    }

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@example.com";

    [Fact]
    public async Task Create_with_a_blank_password_makes_one_up_that_signs_in()
    {
        var (admin, users, scope) = Services();
        using var _ = scope;
        var email = NewEmail();

        var result = await admin.CreateAsync($"  {email} ", "", isAdmin: false);

        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
        Assert.False(string.IsNullOrEmpty(result.Password));
        var user = await users.FindByEmailAsync(email);
        Assert.NotNull(user);
        Assert.Equal(result.UserId, user.Id);
        Assert.True(user.EmailConfirmed);
        Assert.True(await users.CheckPasswordAsync(user, result.Password));
        Assert.False(await users.IsInRoleAsync(user, UserAdminService.AdminRole));
    }

    [Fact]
    public async Task Create_admin_adds_the_role_even_on_a_database_without_it()
    {
        var (admin, users, scope) = Services();
        using var _ = scope;

        var result = await admin.CreateAsync(NewEmail(), Password, isAdmin: true);

        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
        Assert.Equal(Password, result.Password);
        Assert.True(await users.IsInRoleAsync((await users.FindByIdAsync(result.UserId!))!, UserAdminService.AdminRole));
    }

    [Fact]
    public async Task Create_refuses_a_duplicate_email_and_a_weak_password()
    {
        var (admin, _, scope) = Services();
        using var __ = scope;
        var email = NewEmail();
        await admin.CreateAsync(email, Password, false);

        var duplicate = await admin.CreateAsync(email.ToUpperInvariant(), Password, false);
        var weak = await admin.CreateAsync(NewEmail(), "abc", false);

        Assert.False(duplicate.Succeeded);
        Assert.Contains("already a login", duplicate.Errors.Single());
        Assert.False(weak.Succeeded);
        Assert.NotEmpty(weak.Errors);
    }

    [Fact]
    public async Task Generated_passwords_meet_the_sites_password_rules()
    {
        var (_, users, scope) = Services();
        using var __ = scope;
        var user = new ApplicationUser { UserName = "x", Email = "x@example.com" };

        for (var i = 0; i < 50; i++)
        {
            var password = UserAdminService.GeneratePassword();
            foreach (var validator in users.PasswordValidators)
                Assert.True((await validator.ValidateAsync(users, user, password)).Succeeded, password);
        }
    }

    [Fact]
    public async Task SetPassword_replaces_it_confirms_the_account_and_clears_failed_logins()
    {
        var (admin, users, scope) = Services();
        using var _ = scope;
        var created = await admin.CreateAsync(NewEmail(), Password, false);
        var user = (await users.FindByIdAsync(created.UserId!))!;
        user.EmailConfirmed = false;            // e.g. an old self-registration
        await users.UpdateAsync(user);
        await users.AccessFailedAsync(user);
        var stamp = user.SecurityStamp;

        var result = await admin.SetPasswordAsync(user.Id, null);

        Assert.True(result.Succeeded, string.Join("; ", result.Errors));
        user = (await users.FindByIdAsync(user.Id))!;
        Assert.True(await users.CheckPasswordAsync(user, result.Password!));
        Assert.False(await users.CheckPasswordAsync(user, Password));
        Assert.True(user.EmailConfirmed);
        Assert.Equal(0, user.AccessFailedCount);
        Assert.NotEqual(stamp, user.SecurityStamp);   // other sessions end
    }

    [Fact]
    public async Task Admin_role_can_be_given_and_taken_but_not_from_yourself()
    {
        var (admin, users, scope) = Services();
        using var _ = scope;
        var me = (await admin.CreateAsync(NewEmail(), Password, true)).UserId;
        var other = (await admin.CreateAsync(NewEmail(), Password, false)).UserId;

        Assert.True((await admin.SetAdminAsync(other, true, me)).Succeeded);
        Assert.True((await admin.GetAsync(other))!.IsAdmin);
        Assert.True((await admin.SetAdminAsync(other, true, me)).Succeeded);   // already admin: no-op, no error
        Assert.True((await admin.SetAdminAsync(other, false, me)).Succeeded);
        Assert.False((await admin.GetAsync(other))!.IsAdmin);

        var self = await admin.SetAdminAsync(me, false, me);
        Assert.False(self.Succeeded);
        Assert.True((await admin.GetAsync(me))!.IsAdmin);
    }

    [Fact]
    public async Task Locking_stops_sign_in_and_unlocking_restores_it_but_you_cant_lock_yourself()
    {
        var (admin, users, scope) = Services();
        using var _ = scope;
        var me = (await admin.CreateAsync(NewEmail(), Password, true)).UserId;
        var other = (await admin.CreateAsync(NewEmail(), Password, false)).UserId;
        var stamp = (await users.FindByIdAsync(other!))!.SecurityStamp;

        Assert.True((await admin.SetLockedAsync(other, true, me)).Succeeded);
        var locked = (await users.FindByIdAsync(other!))!;
        Assert.True(await users.IsLockedOutAsync(locked));
        Assert.NotEqual(stamp, locked.SecurityStamp);
        Assert.True((await admin.GetAsync(other))!.IsLocked);
        Assert.Contains(await admin.ListAsync(), u => u.Id == other && u.IsLocked);

        Assert.True((await admin.SetLockedAsync(other, false, me)).Succeeded);
        Assert.False(await users.IsLockedOutAsync((await users.FindByIdAsync(other!))!));

        Assert.False((await admin.SetLockedAsync(me, true, me)).Succeeded);
        Assert.False((await admin.GetAsync(me))!.IsLocked);
    }

    [Fact]
    public async Task Delete_removes_others_but_not_yourself_and_reports_missing_users()
    {
        var (admin, users, scope) = Services();
        using var _ = scope;
        var me = (await admin.CreateAsync(NewEmail(), Password, true)).UserId;
        var other = (await admin.CreateAsync(NewEmail(), Password, false)).UserId;

        Assert.False((await admin.DeleteAsync(me, me)).Succeeded);
        Assert.True((await admin.DeleteAsync(other, me)).Succeeded);

        Assert.Null(await users.FindByIdAsync(other!));
        Assert.NotNull(await users.FindByIdAsync(me!));
        Assert.True((await admin.DeleteAsync(other, me)).NotFound);
        Assert.True((await admin.SetPasswordAsync("no-such-id", null)).NotFound);
    }
}
