namespace RssToInstapaper.Client.Extensions;

/// <summary>
/// Optional UI extension slots rendered by <c>Client.Core</c> when non-null (specs/07-extensibility.md §5.2).
/// In the self-hosted client <see cref="UseEmailLogin"/> defaults to <see langword="false"/> and every
/// <see cref="Type"/> slot defaults to <see langword="null"/>.
/// </summary>
public interface IClientUiExtensions
{
    bool UseEmailLogin => false;
    Type? MainBannerExtra => null;
    Type? NavMenuExtra => null;
    Type? SettingsExtra => null;
    Type? DashboardLimitNotice => null;
    Type? FeedCardStatusExtra => null;
    Type? PollIntervalNotice => null;
    Type? LoginFooterExtra => null;
    Type? AdminUsersSectionOverride => null;
    Type? AdminExtra => null;
    Type? AboutPageOverride => null;
    Type? AnonymousHomeOverride => null;
}

/// <summary>Default no-op UI extensions for the self-hosted client.</summary>
public sealed class EmptyClientUiExtensions : IClientUiExtensions;
