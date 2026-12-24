namespace RssToInstapaper.Server.Identity;

/// <summary>Named authorization policies (registered in <see cref="AppIdentityServiceCollectionExtensions"/>).</summary>
public static class AuthorizationPolicies
{
    /// <summary>Signed-in user with the Admin role. Use as <c>.RequireAuthorization(AuthorizationPolicies.Admin)</c>.</summary>
    public const string Admin = "Admin";
}
