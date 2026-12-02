using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using MindAttic.Authentication;
using MindAttic.Authentication.Services;

namespace Tutor.Shared.Services;

/// <summary>
/// The Users page's state-changing actions (create, update profile, change role, reset password,
/// (de)activate), each authorized on the server against <see cref="MaPolicies.Admin"/> before it touches
/// anything — this is the most sensitive admin surface in Tutor. The page's <c>[Authorize]</c> attribute
/// and its hidden controls are presentation: a Blazor Server event handler runs with whatever principal
/// the circuit carries, which can go stale while the circuit stays open, so the check lives here, the way
/// <see cref="LibraryAdminActions"/> guards the library (TUT-T146).
/// </summary>
public sealed class UserAdminActions
{
    private readonly IAuthorizationService authorization;
    private readonly IUserAdminService userAdmin;

    public UserAdminActions(IAuthorizationService authorization, IUserAdminService userAdmin)
    {
        this.authorization = authorization;
        this.userAdmin = userAdmin;
    }

    /// <summary>True when <paramref name="user"/> satisfies the Admin policy.</summary>
    public async Task<bool> IsAdminAsync(ClaimsPrincipal user) =>
        (await authorization.AuthorizeAsync(user, resource: null, MaPolicies.Admin)).Succeeded;

    /// <summary>Throws <see cref="UnauthorizedAccessException"/> unless <paramref name="user"/> is an admin.</summary>
    public async Task EnsureAdminAsync(ClaimsPrincipal user)
    {
        if (!await IsAdminAsync(user))
            throw new UnauthorizedAccessException("Only an admin can manage users.");
    }

    public async Task<IReadOnlyList<AuthUserSummary>> ListAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        await EnsureAdminAsync(user);
        return await userAdmin.ListAsync(ct);
    }

    public async Task<CreateUserResult> CreateAsync(ClaimsPrincipal user, string userName, string? email, string role,
        string password, bool mustChangePassword = true, CancellationToken ct = default)
    {
        await EnsureAdminAsync(user);
        return await userAdmin.CreateAsync(userName, email, role, password, mustChangePassword, ct: ct);
    }

    public async Task<AdminActionResult> SetRoleAsync(ClaimsPrincipal user, Guid id, string role, CancellationToken ct = default)
    {
        await EnsureAdminAsync(user);
        return await userAdmin.SetRoleAsync(id, role, ct);
    }

    public async Task<AdminActionResult> SetActiveAsync(ClaimsPrincipal user, Guid id, bool active, CancellationToken ct = default)
    {
        await EnsureAdminAsync(user);
        return await userAdmin.SetActiveAsync(id, active, ct);
    }

    public async Task<AdminActionResult> UpdateProfileAsync(ClaimsPrincipal user, Guid id, string? email, CancellationToken ct = default)
    {
        await EnsureAdminAsync(user);
        return await userAdmin.UpdateProfileAsync(id, email, ct: ct);
    }

    public async Task<AdminActionResult> ResetPasswordAsync(ClaimsPrincipal user, Guid id, string newPassword,
        bool requireChange = true, CancellationToken ct = default)
    {
        await EnsureAdminAsync(user);
        return await userAdmin.ResetPasswordAsync(id, newPassword, requireChange, ct);
    }
}
