using Microsoft.Extensions.Options;

namespace RssToInstapaper.Server.Configuration;

public static class StorageServiceCollectionExtensions
{
    /// <summary>
    /// Binds <see cref="StorageOptions"/>, resolves the data directory to an absolute path,
    /// and makes sure the data and key directories exist.
    /// </summary>
    public static StorageOptions AddStorage(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var options = configuration.GetSection(StorageOptions.SectionName).Get<StorageOptions>() ?? new StorageOptions();
        options.DataDirectory = Path.GetFullPath(options.DataDirectory, environment.ContentRootPath);

        Directory.CreateDirectory(options.DataDirectory);
        Directory.CreateDirectory(options.KeysDirectory);

        services.AddSingleton(Options.Create(options));
        return options;
    }
}
