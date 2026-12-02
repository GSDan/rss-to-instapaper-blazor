using Microsoft.Extensions.DependencyInjection;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Provisioning;
using RssToInstapaper.Server.Tests.Infrastructure;

namespace RssToInstapaper.Server.Tests.Provisioning;

public sealed class SystemStateServiceTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();
    private readonly ServiceProvider _services;
    private readonly SystemStateService _service;

    public SystemStateServiceTests()
    {
        _services = new ServiceCollection()
            .AddDbContext<AppDbContext>(options => options.UseAppSqlite(_database.Connection))
            .BuildServiceProvider();
        _service = new SystemStateService(_services.GetRequiredService<IServiceScopeFactory>());
    }

    [Fact]
    public async Task IsProvisioned_NoSettingsRow_IsFalse() =>
        (await _service.IsProvisionedAsync()).Should().BeFalse();

    [Fact]
    public async Task IsProvisioned_SettingsRowNotProvisioned_IsFalse()
    {
        await SaveSettingsAsync(isProvisioned: false);

        (await _service.IsProvisionedAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task IsProvisioned_ReadsTheDatabaseUntilTrue()
    {
        (await _service.IsProvisionedAsync()).Should().BeFalse();

        await SaveSettingsAsync(isProvisioned: true);

        (await _service.IsProvisionedAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task IsProvisioned_OnceTrue_IsCachedWithoutRequeryingTheDatabase()
    {
        await SaveSettingsAsync(isProvisioned: true);
        (await _service.IsProvisionedAsync()).Should().BeTrue();

        _database.Connection.Close(); // any further query would now fail

        (await _service.IsProvisionedAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task MarkProvisioned_SkipsTheDatabase()
    {
        _service.MarkProvisioned();
        _database.Connection.Close();

        (await _service.IsProvisionedAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task BootstrapLock_IsExclusiveUntilReleased()
    {
        var first = await _service.AcquireBootstrapLockAsync();

        var second = _service.AcquireBootstrapLockAsync();
        await Task.Delay(50);
        second.IsCompleted.Should().BeFalse();

        first.Dispose();
        first.Dispose(); // double-dispose must not over-release

        (await second.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
        var third = _service.AcquireBootstrapLockAsync();
        (await third.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
    }

    private async Task SaveSettingsAsync(bool isProvisioned)
    {
        await using var db = _database.CreateContext();
        db.AppSettings.Add(new AppSettings { IsProvisioned = isProvisioned });
        await db.SaveChangesAsync();
    }

    public void Dispose()
    {
        _services.Dispose();
        _database.Dispose();
    }
}
