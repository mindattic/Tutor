using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using MindAttic.Authentication;
using MindAttic.Authentication.Services;
using Tutor.Shared.Services;
using Tutor.Tests.Fakes;

namespace Tutor.Tests;

/// <summary>
/// UserAdminActions guards every mutating call against MaPolicies.Admin before it ever reaches
/// IUserAdminService — the most sensitive admin surface in Tutor, guarded the same way
/// LibraryAdminActions guards the Course Library (TUT-T146; flagged by its Opus review, TUT-T306).
/// The Admin policy is registered exactly as MindAttic.Authentication does with MFA off (role only),
/// which is Tutor's configuration.
/// </summary>
public class UserAdminActionsTests
{
    private ServiceProvider authz = null!;
    private FakeUserAdminService userAdmin = null!;
    private UserAdminActions actions = null!;

    [SetUp]
    public void SetUp()
    {
        authz = new ServiceCollection()
            .AddLogging()
            .AddAuthorizationCore(o => o.AddPolicy(MaPolicies.Admin, p => p.RequireRole(MaRoles.Admin)))
            .BuildServiceProvider();
        userAdmin = new FakeUserAdminService();
        actions = new UserAdminActions(authz.GetRequiredService<IAuthorizationService>(), userAdmin);
    }

    [TearDown]
    public void TearDown() => authz.Dispose();

    private static ClaimsPrincipal Principal(string? role) => role == null
        ? new ClaimsPrincipal(new ClaimsIdentity())   // anonymous
        : new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "someone"), new Claim(ClaimTypes.Role, role)], "test"));

    [TestCase("Student")]
    [TestCase(null)]
    public void NonAdmin_MutatingCalls_AreRefused_AndNeverReachTheService(string? role)
    {
        var user = Principal(role);
        var id = Guid.NewGuid();

        Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            actions.CreateAsync(user, "newuser", null, "Student", "p@ssw0rd!"));
        Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            actions.UpdateProfileAsync(user, id, "a@b.com"));
        Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            actions.SetRoleAsync(user, id, MaRoles.Admin));
        Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            actions.ResetPasswordAsync(user, id, "newp@ssw0rd!"));
        Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            actions.SetActiveAsync(user, id, false));

        Assert.That(userAdmin.Calls, Is.Empty, "no mutating method should reach the service for a non-admin");
    }

    [Test]
    public async Task Admin_MutatingCalls_SucceedAndReachTheService()
    {
        var admin = Principal(MaRoles.Admin);
        var id = Guid.NewGuid();

        Assert.That(await actions.IsAdminAsync(admin), Is.True);

        var created = await actions.CreateAsync(admin, "newuser", null, "Student", "p@ssw0rd!");
        Assert.That(created.Ok, Is.True);
        Assert.That((await actions.UpdateProfileAsync(admin, id, "a@b.com")).Ok, Is.True);
        Assert.That((await actions.SetRoleAsync(admin, id, MaRoles.Admin)).Ok, Is.True);
        Assert.That((await actions.ResetPasswordAsync(admin, id, "newp@ssw0rd!")).Ok, Is.True);
        Assert.That((await actions.SetActiveAsync(admin, id, false)).Ok, Is.True);

        Assert.That(userAdmin.Calls, Is.EquivalentTo(new[]
        {
            nameof(IUserAdminService.CreateAsync),
            nameof(IUserAdminService.UpdateProfileAsync),
            nameof(IUserAdminService.SetRoleAsync),
            nameof(IUserAdminService.ResetPasswordAsync),
            nameof(IUserAdminService.SetActiveAsync),
        }));
    }
}
