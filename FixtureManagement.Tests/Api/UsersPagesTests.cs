using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using FixtureManagement.Server.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace FixtureManagement.Tests.Api;

/// <summary>Self-registration is closed and only admins can open the Users pages.</summary>
public class UsersPagesTests(TestWebApplicationFactory factory) : IClassFixture<TestWebApplicationFactory>
{
    private const string AdminEmail = "admin-tester@example.com";
    private const string AdminPassword = "Admin-Passw0rd!";
    private static readonly SemaphoreSlim AdminLock = new(1, 1);
    private static readonly HashSet<TestWebApplicationFactory> AdminCreated = [];

    private static readonly Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions NoRedirects = new() { AllowAutoRedirect = false };

    private async Task<HttpClient> AdminClientAsync()
    {
        await AdminLock.WaitAsync();
        try
        {
            if (AdminCreated.Add(factory))
                await factory.CreateUserAsync(AdminEmail, AdminPassword, isAdmin: true);
        }
        finally { AdminLock.Release(); }
        return await factory.CreateAuthenticatedClientAsync(AdminEmail, AdminPassword, NoRedirects);
    }

    [Fact]
    public async Task Api_register_is_gone()
    {
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/register", new { email = "new@example.com", password = "New-Passw0rd!" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync("new@example.com"));
    }

    [Theory]
    [InlineData("/Account/Register")]
    [InlineData("/Account/RegisterConfirmation?email=tester@example.com")]
    [InlineData("/Account/ResendEmailConfirmation")]
    public async Task Registration_pages_are_gone(string url)
    {
        var response = await factory.CreateClient(NoRedirects).GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Login_page_no_longer_offers_registration()
    {
        var html = await factory.CreateClient().GetStringAsync("/Account/Login");
        Assert.DoesNotContain("Register", html);
        Assert.Contains("Ask a Fixture Manager admin", html);
    }

    [Theory]
    [InlineData("/users")]
    [InlineData("/users/create")]
    public async Task Users_pages_need_a_signed_in_admin(string url)
    {
        var anonymous = await factory.CreateClient(NoRedirects).GetAsync(url);
        var nonAdmin = await (await factory.CreateAuthenticatedClientAsync(
            TestWebApplicationFactory.UserEmail, TestWebApplicationFactory.UserPassword, NoRedirects)).GetAsync(url);

        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.Contains("Account/Login", anonymous.Headers.Location!.ToString());
        Assert.NotEqual(HttpStatusCode.OK, nonAdmin.StatusCode);
        Assert.DoesNotContain("Add user", await nonAdmin.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Admin_sees_the_list_and_can_add_a_user_who_can_then_sign_in()
    {
        var client = await AdminClientAsync();
        var list = await client.GetStringAsync("/users");
        Assert.Contains(AdminEmail, list);
        Assert.Contains(TestWebApplicationFactory.UserEmail, list);

        var form = await client.GetStringAsync("/users/create");
        var response = await client.PostAsync("/users/create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "create",
            ["__RequestVerificationToken"] = AntiforgeryToken(form),
            ["Input.Email"] = "added@example.com",
            ["Input.Password"] = "",
            ["Input.IsAdmin"] = "false",
        }));

        var html = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Login added.", html);
        Assert.Contains("mailto:added@example.com?subject=", html);
        var password = WebUtility.HtmlDecode(Regex.Match(html, "<code[^>]*>([^<]+)</code>").Groups[1].Value);

        var login = await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { email = "added@example.com", password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task Admin_can_set_a_password_make_admin_lock_and_delete_from_the_manage_pages()
    {
        var client = await AdminClientAsync();
        await factory.CreateUserAsync("managed@example.com", "Old-Passw0rd!");
        string id;
        using (var scope = factory.Services.CreateScope())
            id = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync("managed@example.com"))!.Id;
        var url = $"/users/edit?id={id}";

        async Task<string> Post(string handler, Dictionary<string, string> fields)
        {
            var form = await client.GetStringAsync(url);
            fields["_handler"] = handler;
            fields["__RequestVerificationToken"] = AntiforgeryToken(form);
            var response = await client.PostAsync(url, new FormUrlEncodedContent(fields));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }

        var afterPassword = await Post("password", new() { ["Password.NewPassword"] = "New-Passw0rd!" });
        Assert.Contains("Password changed.", afterPassword);
        Assert.Contains("New-Passw0rd!", afterPassword);

        var afterAdmin = await Post("admin", new() { ["MakeAdmin"] = "True" });
        Assert.Contains("They&#x27;re now an admin.", afterAdmin);
        Assert.Contains("Remove Admin", afterAdmin);

        var afterLock = await Post("lock", new() { ["Lock"] = "True" });
        Assert.Contains("Locked: they can&#x27;t sign in now.", afterLock);
        var login = await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { email = "managed@example.com", password = "New-Passw0rd!" });
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);

        var deleteForm = await client.GetStringAsync($"/users/delete?id={id}");
        var deleted = await client.PostAsync($"/users/delete?id={id}", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "delete",
            ["__RequestVerificationToken"] = AntiforgeryToken(deleteForm),
        }));
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        using (var scope = factory.Services.CreateScope())
            Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(id));
    }

    [Fact]
    public async Task Admins_own_manage_page_has_no_lock_or_admin_buttons()
    {
        var client = await AdminClientAsync();
        string id;
        using (var scope = factory.Services.CreateScope())
            id = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(AdminEmail))!.Id;

        var html = await client.GetStringAsync($"/users/edit?id={id}");

        Assert.Contains("This is you", html);
        Assert.DoesNotContain("Remove Admin", html);
        Assert.DoesNotContain(">Lock<", html);
        Assert.DoesNotContain("Delete this user", html);
    }

    private static string AntiforgeryToken(string html) => WebUtility.HtmlDecode(
        Regex.Match(html, "<input[^>]*name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
}
