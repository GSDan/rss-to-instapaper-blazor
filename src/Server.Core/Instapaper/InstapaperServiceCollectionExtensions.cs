using Microsoft.Extensions.Options;

namespace RssToInstapaper.Server.Instapaper;

public static class InstapaperServiceCollectionExtensions
{
    public static IServiceCollection AddInstapaper(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<InstapaperOptions>(configuration.GetSection(InstapaperOptions.SectionName));

        services.AddHttpClient<IInstapaperOAuthClient, InstapaperOAuthClient>((sp, client) =>
            client.Timeout = sp.GetRequiredService<IOptions<InstapaperOptions>>().Value.Timeout);

        services.AddHttpClient<IInstapaperAccountClient, InstapaperAccountClient>((sp, client) =>
            client.Timeout = sp.GetRequiredService<IOptions<InstapaperOptions>>().Value.Timeout);

        services.AddHttpClient<IInstapaperBookmarkClient, InstapaperBookmarkClient>((sp, client) =>
            client.Timeout = sp.GetRequiredService<IOptions<InstapaperOptions>>().Value.Timeout);

        services.AddSingleton<OAuthStateCookie>();
        return services;
    }
}
