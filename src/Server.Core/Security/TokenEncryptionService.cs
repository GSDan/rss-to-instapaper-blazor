using Microsoft.AspNetCore.DataProtection;

namespace RssToInstapaper.Server.Security;

/// <summary>
/// Encrypts secrets stored in the database: users' Instapaper access tokens and the global
/// OAuth client secret (specs/01-architecture-srs.md §2 "Token Encryption at Rest").
/// </summary>
public interface ITokenEncryptionService
{
    string Protect(string plaintext);

    /// <exception cref="System.Security.Cryptography.CryptographicException">
    /// The ciphertext is corrupt or was produced with a key that is no longer in the key ring
    /// (e.g. the /app/data/keys directory was lost).
    /// </exception>
    string Unprotect(string ciphertext);
}

internal sealed class TokenEncryptionService(IDataProtectionProvider provider) : ITokenEncryptionService
{
    // Changing this string makes every stored secret unreadable.
    internal const string Purpose = "RssToInstapaper.Secrets.v1";

    private readonly IDataProtector _protector = provider.CreateProtector(Purpose);

    public string Protect(string plaintext) => _protector.Protect(plaintext);

    public string Unprotect(string ciphertext) => _protector.Unprotect(ciphertext);
}
