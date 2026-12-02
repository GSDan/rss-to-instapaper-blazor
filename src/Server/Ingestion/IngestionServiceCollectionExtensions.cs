namespace RssToInstapaper.Server.Ingestion;

public static class IngestionServiceCollectionExtensions
{
    public static IServiceCollection AddIngestion(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<IngestionOptions>(configuration.GetSection(IngestionOptions.SectionName));
        services.AddSingleton<FeedSyncTracker>();
        services.AddScoped<FeedPoller>();
        services.AddScoped<ArticlePusher>();
        services.AddHostedService<FeedPollingBackgroundService>();
        return services;
    }
}
