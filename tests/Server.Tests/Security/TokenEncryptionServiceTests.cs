using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using RssToInstapaper.Server.Configuration;
using RssToInstapaper.Server.Security;

namespace RssToInstapaper.Server.Tests.Security;

/// <summary>specs/05-testing-strategy.md Module D.</summary>
public sealed class TokenEncryptionServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rss-to-instapaper-tests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("instapaper-access-token-0123456789abcdef")]
    [InlineData("client$ecret with spaces, quotes \" and unicode ✓")]
    [InlineData("")]
    public void ProtectAndUnprotect_WithPersistedDataProtection_PreservesExactSecrets(string secret)
    {
        var service = CreateService(_root);

        var ciphertext = service.Protect(secret);

        service.Unprotect(ciphertext).Should().Be(secret);
    }

    [Fact]
    public void Protect_DoesNotStorePlaintext()
    {
        const string secret = "instapaper-access-token-0123456789abcdef";

        var ciphertext = CreateService(_root).Protect(secret);

        ciphertext.Should().NotContain(secret);
    }

    [Fact]
    public void Protect_PersistsKeyRingToKeysDirectory()
    {
        CreateService(_root).Protect("secret");

        Directory.GetFiles(Path.Combine(_root, "keys"), "key-*.xml").Should().NotBeEmpty();
    }

    [Fact]
    public void Unprotect_AfterRestartWithSameKeysDirectory_Succeeds()
    {
        var ciphertext = CreateService(_root).Protect("survives-container-recreation");

        var afterRestart = CreateService(_root); // fresh container, same mounted volume

        afterRestart.Unprotect(ciphertext).Should().Be("survives-container-recreation");
    }

    [Fact]
    public void Unprotect_WithLostKeyRing_ThrowsCryptographicException()
    {
        var ciphertext = CreateService(_root).Protect("secret");

        var withDifferentKeys = CreateService(Path.Combine(_root, "other-volume"));
        var unprotect = () => withDifferentKeys.Unprotect(ciphertext);

        unprotect.Should().Throw<CryptographicException>();
    }

    private static ITokenEncryptionService CreateService(string dataDirectory)
    {
        var storage = new StorageOptions { DataDirectory = dataDirectory };
        Directory.CreateDirectory(storage.KeysDirectory);

        return new ServiceCollection()
            .AddSecretEncryption(storage)
            .BuildServiceProvider()
            .GetRequiredService<ITokenEncryptionService>();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
