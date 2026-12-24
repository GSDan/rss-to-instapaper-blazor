using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace RssToInstapaper.Server.Feeds;

public static class FeedServiceCollectionExtensions
{
    public static IServiceCollection AddFeeds(
        this IServiceCollection services,
        IConfiguration? configuration = null,
        RssToInstapaperCoreOptions? coreOptions = null)
    {
        if (configuration is not null)
        {
            services.Configure<FeedLimitsOptions>(configuration.GetSection(FeedLimitsOptions.SectionName));
            services.Configure<OutboundNetworkOptions>(configuration.GetSection(OutboundNetworkOptions.SectionName));
        }

        services.TryAddScoped<IFeedLimitsService, ConfiguredFeedLimitsService>();
        services.AddSingleton<FeedActivationLock>();
        services.AddMemoryCache();

        var faviconClient = services.AddHttpClient<IFaviconService, FaviconService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("RssToInstapaper/1.0");
        }).ConfigurePrimaryHttpMessageHandler(sp =>
            OutboundNetworkPolicy.CreateHandler(sp.GetRequiredService<IOptions<OutboundNetworkOptions>>().Value));

        var feedClient = services.AddHttpClient<IFeedFetcher, FeedFetcher>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("RssToInstapaper/1.0");
        }).ConfigurePrimaryHttpMessageHandler(sp =>
            OutboundNetworkPolicy.CreateHandler(sp.GetRequiredService<IOptions<OutboundNetworkOptions>>().Value));

        coreOptions?.ConfigureFaviconHttpClient?.Invoke(faviconClient);
        coreOptions?.ConfigureFeedFetcherHttpClient?.Invoke(feedClient);
        return services;
    }
}
