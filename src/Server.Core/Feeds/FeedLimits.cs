using Microsoft.Extensions.Options;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Feeds;

/// <summary>Effective per-user feed limits (specs/07-extensibility.md §3.1).</summary>
public sealed record UserFeedLimits(
    int? MaxActiveFeeds,
    int MinPollIntervalMinutes,
    int MaxPollIntervalMinutes,
    bool AllowManualSync,
    TimeSpan? ManualSyncCooldown)
{
    public static readonly UserFeedLimits Unlimited = new(
        MaxActiveFeeds: null,
        MinPollIntervalMinutes: FeedSubscription.MinPollIntervalMinutes,
        MaxPollIntervalMinutes: FeedSubscription.MaxPollIntervalMinutes,
        AllowManualSync: true,
        ManualSyncCooldown: null);

    /// <summary>Clamps bounds into the valid system range (<c>15..1440</c>, <c>Min &lt;= Max</c>) and normalizes cooldown.</summary>
    public UserFeedLimits Normalize()
    {
        var min = Math.Clamp(MinPollIntervalMinutes, FeedSubscription.MinPollIntervalMinutes, FeedSubscription.MaxPollIntervalMinutes);
        var max = Math.Clamp(MaxPollIntervalMinutes, min, FeedSubscription.MaxPollIntervalMinutes);
        var maxActive = MaxActiveFeeds is { } cap ? Math.Max(0, cap) : (int?)null;
        var cooldown = AllowManualSync && ManualSyncCooldown is { } c && c > TimeSpan.Zero ? c : (TimeSpan?)null;
        return new UserFeedLimits(maxActive, min, max, AllowManualSync, cooldown);
    }

    public int ClampPollInterval(int minutes) => Math.Clamp(minutes, MinPollIntervalMinutes, MaxPollIntervalMinutes);

    public FeedLimitsDto ToDto() => new()
    {
        MaxActiveFeeds = MaxActiveFeeds,
        MinPollIntervalMinutes = MinPollIntervalMinutes,
        MaxPollIntervalMinutes = MaxPollIntervalMinutes,
        AllowManualSync = AllowManualSync,
        ManualSyncCooldownSeconds = ManualSyncCooldown is { } c ? (int)Math.Ceiling(c.TotalSeconds) : null,
    };
}

/// <summary>Resolves feed limits for a user. Replace via DI for custom per-user policies (specs/07-extensibility.md §3).</summary>
public interface IFeedLimitsService
{
    Task<UserFeedLimits> GetLimitsAsync(Guid userId, CancellationToken ct);
}

/// <summary>Optional global feed limits bound from <c>Feeds:Limits</c> (specs/07-extensibility.md §3.2).</summary>
public sealed class FeedLimitsOptions
{
    public const string SectionName = "Feeds:Limits";

    public int? MaxActiveFeeds { get; set; }
    public int MinPollIntervalMinutes { get; set; } = FeedSubscription.MinPollIntervalMinutes;
    public int MaxPollIntervalMinutes { get; set; } = FeedSubscription.MaxPollIntervalMinutes;
    public bool AllowManualSync { get; set; } = true;
    public TimeSpan? ManualSyncCooldown { get; set; }
}

/// <summary>Default <see cref="IFeedLimitsService"/> reading optional global limits from configuration.</summary>
public sealed class ConfiguredFeedLimitsService(IOptions<FeedLimitsOptions> options) : IFeedLimitsService
{
    private readonly UserFeedLimits _limits = new UserFeedLimits(
        options.Value.MaxActiveFeeds,
        options.Value.MinPollIntervalMinutes,
        options.Value.MaxPollIntervalMinutes,
        options.Value.AllowManualSync,
        options.Value.ManualSyncCooldown).Normalize();

    public Task<UserFeedLimits> GetLimitsAsync(Guid userId, CancellationToken ct) => Task.FromResult(_limits);
}
