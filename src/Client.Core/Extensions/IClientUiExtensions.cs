namespace RssToInstapaper.Client.Extensions;

/// <summary>
/// Optional UI extension slots rendered by <c>Client.Core</c> when non-null (specs/07-extensibility.md §5.2).
/// In the self-hosted client every slot defaults to <see langword="null"/>.
/// </summary>
public interface IClientUiExtensions
{
    Type? NavMenuExtra => null;
    Type? SettingsExtra => null;
    Type? DashboardLimitNotice => null;
    Type? PollIntervalNotice => null;
    Type? LoginFooterExtra => null;
    Type? AdminExtra => null;
    Type? AboutPageOverride => null;
}

/// <summary>Default no-op UI extensions for the self-hosted client.</summary>
public sealed class EmptyClientUiExtensions : IClientUiExtensions;
