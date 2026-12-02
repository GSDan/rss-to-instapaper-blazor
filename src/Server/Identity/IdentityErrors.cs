using Microsoft.AspNetCore.Identity;
using RssToInstapaper.Server.Persistence.Entities;

namespace RssToInstapaper.Server.Identity;

/// <summary>Maps Identity results onto request fields so forms can show errors next to the right input.</summary>
internal static class IdentityErrors
{
    /// <summary>Password-policy errors go to <paramref name="passwordField"/>, everything else (username) to <paramref name="usernameField"/>.</summary>
    public static Dictionary<string, string[]> ToFieldErrors(
        IEnumerable<IdentityError> errors, string usernameField, string passwordField) =>
        errors
            .GroupBy(e => e.Code.StartsWith("Password", StringComparison.Ordinal) ? passwordField : usernameField)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());

    /// <summary>
    /// Runs Identity's password validators up front, so all field errors can be returned in one response
    /// rather than only after other checks pass.
    /// </summary>
    public static async Task AddPasswordErrorsAsync(
        Dictionary<string, string[]> errors, UserManager<ApplicationUser> users, ApplicationUser user, string password, string passwordField)
    {
        foreach (var validator in users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(users, user, password);
            foreach (var error in result.Errors)
            {
                errors[passwordField] = [.. errors.GetValueOrDefault(passwordField, []), error.Description];
            }
        }
    }
}
