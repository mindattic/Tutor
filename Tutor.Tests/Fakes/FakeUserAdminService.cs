using MindAttic.Authentication.Services;

namespace Tutor.Tests.Fakes;

/// <summary>Records which <see cref="IUserAdminService"/> methods were reached, without touching a DB.</summary>
public sealed class FakeUserAdminService : IUserAdminService
{
    public List<string> Calls { get; } = [];

    public Task<IReadOnlyList<AuthUserSummary>> ListAsync(CancellationToken ct = default)
    {
        Calls.Add(nameof(ListAsync));
        return Task.FromResult<IReadOnlyList<AuthUserSummary>>([]);
    }

    public Task<AuthUserSummary?> GetAsync(Guid id, CancellationToken ct = default)
    {
        Calls.Add(nameof(GetAsync));
        return Task.FromResult<AuthUserSummary?>(null);
    }

    public Task<int> CountAsync(CancellationToken ct = default)
    {
        Calls.Add(nameof(CountAsync));
        return Task.FromResult(0);
    }

    public Task<CreateUserResult> CreateAsync(string userName, string? email, string role, string password,
        bool mustChangePassword = true, string? displayName = null, CancellationToken ct = default)
    {
        Calls.Add(nameof(CreateAsync));
        return Task.FromResult(new CreateUserResult(true, Guid.NewGuid(), null));
    }

    public Task<AdminActionResult> SetRoleAsync(Guid id, string role, CancellationToken ct = default)
    {
        Calls.Add(nameof(SetRoleAsync));
        return Task.FromResult(AdminActionResult.Success);
    }

    public Task<AdminActionResult> SetActiveAsync(Guid id, bool active, CancellationToken ct = default)
    {
        Calls.Add(nameof(SetActiveAsync));
        return Task.FromResult(AdminActionResult.Success);
    }

    public Task<AdminActionResult> UpdateProfileAsync(Guid id, string? email, string? displayName = null, CancellationToken ct = default)
    {
        Calls.Add(nameof(UpdateProfileAsync));
        return Task.FromResult(AdminActionResult.Success);
    }

    public Task<AdminActionResult> ResetPasswordAsync(Guid id, string newPassword, bool requireChange = true, CancellationToken ct = default)
    {
        Calls.Add(nameof(ResetPasswordAsync));
        return Task.FromResult(AdminActionResult.Success);
    }
}
