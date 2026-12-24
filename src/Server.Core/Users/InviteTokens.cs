using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Users;

/// <summary>
/// Invite token format and hashing (specs/02-data-models.md InviteToken). Tokens are 256 bits from a CSPRNG,
/// so a fast unsalted SHA-256 is sufficient for storage: there is nothing to brute-force. Only the hash is stored;
/// the plain token exists in the admin's one-time view and the invite link.
/// </summary>
internal static class InviteTokens
{
    private const int TokenBytes = 32;

    public static string Generate() =>
        InviteLinks.TokenPrefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));

    /// <summary>Lower-case hex SHA-256 of the token exactly as given (whitespace trimmed).</summary>
    public static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token.Trim())));
}
