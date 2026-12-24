namespace RssToInstapaper.Server.Identity;

/// <summary>
/// Optional provider for a user's friendly display name returned on <c>GET /api/auth/me</c>
/// (specs/07-extensibility.md §2.3). Replace via DI without altering <c>AppDbContext</c>.
/// </summary>
public interface IUserDisplayNameProvider
{
    Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken ct);
}

/// <summary>Default no-op <see cref="IUserDisplayNameProvider"/> returning <see langword="null"/>.</summary>
public sealed class NullUserDisplayNameProvider : IUserDisplayNameProvider
{
    public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken ct) => Task.FromResult<string?>(null);
}
