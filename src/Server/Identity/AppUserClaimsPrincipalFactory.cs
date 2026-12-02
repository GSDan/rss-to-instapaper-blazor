using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using RssToInstapaper.Server.Persistence.Entities;

namespace RssToInstapaper.Server.Identity;

/// <summary>
/// Emits <see cref="ApplicationUser.Role"/> as a <see cref="ClaimTypes.Role"/> claim at sign-in
/// (the app uses a role column rather than Identity's role tables; specs/02-data-models.md).
/// </summary>
internal sealed class AppUserClaimsPrincipalFactory(UserManager<ApplicationUser> userManager, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<ApplicationUser>(userManager, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(Options.ClaimsIdentity.RoleClaimType, user.Role.ToString()));
        return identity;
    }
}
