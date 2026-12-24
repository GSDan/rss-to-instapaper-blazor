using Microsoft.AspNetCore.DataProtection;
using RssToInstapaper.Server.Configuration;

namespace RssToInstapaper.Server.Security;

public static class EncryptionServiceCollectionExtensions
{
    // Must stay stable across releases: it isolates the key ring, and changing it orphans every stored secret.
    public const string ApplicationName = "RssToInstapaperApp";

    /// <summary>
    /// Configures DataProtection with its key ring persisted to <see cref="StorageOptions.KeysDirectory"/>
    /// (so keys survive container recreation) and registers <see cref="ITokenEncryptionService"/>.
    /// </summary>
    public static IServiceCollection AddSecretEncryption(this IServiceCollection services, StorageOptions storage)
    {
        services.AddDataProtection()
            .PersistKeysToFileSystem(new DirectoryInfo(storage.KeysDirectory))
            .SetApplicationName(ApplicationName);

        services.AddSingleton<ITokenEncryptionService, TokenEncryptionService>();
        return services;
    }
}
