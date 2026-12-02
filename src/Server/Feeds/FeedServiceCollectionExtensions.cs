namespace RssToInstapaper.Server.Feeds;

public static class FeedServiceCollectionExtensions
{
    public static IServiceCollection AddFeeds(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.AddHttpClient<IFaviconService, FaviconService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("RssToInstapaper/1.0");
        });
        services.AddHttpClient<IFeedFetcher, FeedFetcher>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("RssToInstapaper/1.0");
        });
        return services;
    }
}
