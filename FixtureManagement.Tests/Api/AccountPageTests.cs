using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FixtureManagement.Tests.Api;

/// <summary>The signed-in user's own page (Account/Manage): email + change password, nothing else.</summary>
public class AccountPageTests(TestWebApplicationFactory factory) : IClassFixture<TestWebApplicationFactory>
{
    private static readonly WebApplicationFactoryClientOptions NoRedirects = new() { AllowAutoRedirect = false };

    [Theory]
    [InlineData("/Account/Manage/Email")]
    [InlineData("/Account/Manage/PersonalData")]
    [InlineData("/Account/Manage/DeletePersonalData")]
    [InlineData("/Account/Manage/TwoFactorAuthentication")]
    [InlineData("/Account/Manage/EnableAuthenticator")]
    [InlineData("/Account/Manage/ExternalLogins")]
    [InlineData("/Account/Manage/SetPassword")]
    public async Task The_templates_other_account_pages_are_gone(string url)
    {
        var client = await factory.CreateAuthenticatedClientAsync(
            TestWebApplicationFactory.UserEmail, TestWebApplicationFactory.UserPassword, NoRedirects);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Account_page_shows_the_email_and_only_a_change_password_form()
    {
        var client = await factory.CreateAuthenticatedClientAsync(
            TestWebApplicationFactory.UserEmail, TestWebApplicationFactory.UserPassword, NoRedirects);

        var html = await client.GetStringAsync("/Account/Manage");

        Assert.Contains("My account", html);
        Assert.Contains(TestWebApplicationFactory.UserEmail, html);
        Assert.Contains("Change password", html);
        Assert.DoesNotContain("Phone number", html);
        Assert.DoesNotContain("Personal data", html);
        // One page form (the menu's Logout form is a plain form without a _handler).
        Assert.Single(Regex.Matches(html, "name=\"_handler\""));
        Assert.Contains("value=\"change-password\"", html);
    }

    [Fact]
    public async Task Changing_the_password_works()
    {
        const string email = "changer@example.com", oldPassword = "Old-Passw0rd!", newPassword = "Brand-New-Passw0rd!";
        await factory.CreateUserAsync(email, oldPassword);
        var client = await factory.CreateAuthenticatedClientAsync(email, oldPassword, NoRedirects);

        var form = await client.GetStringAsync("/Account/Manage");
        var response = await client.PostAsync("/Account/Manage", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "change-password",
            ["__RequestVerificationToken"] = WebUtility.HtmlDecode(Regex.Match(form,
                "<input[^>]*name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value),
            ["Input.OldPassword"] = oldPassword,
            ["Input.NewPassword"] = newPassword,
            ["Input.ConfirmPassword"] = newPassword,
        }));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var login = await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { email, password = newPassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task Account_page_needs_signing_in()
    {
        var response = await factory.CreateClient(NoRedirects).GetAsync("/Account/Manage");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("Account/Login", response.Headers.Location!.ToString());
    }
}
