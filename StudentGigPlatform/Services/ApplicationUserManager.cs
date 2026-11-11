using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using StudentGigPlatform.Models;

namespace StudentGigPlatform.Services;

/// <summary>
/// Extends Identity's UserManager so that EVERY new account gets the "Student" role.
///
/// WHY here and not in the Register page?
///   Identity's built-in UI (and any future admin or seed code) all create users through
///   UserManager.CreateAsync. Hooking in at this single point guarantees the rule holds no matter
///   which screen created the user, without scaffolding and maintaining Identity's Razor pages.
/// </summary>
public class ApplicationUserManager : UserManager<User>
{
    public ApplicationUserManager(
        IUserStore<User> store,
        IOptions<IdentityOptions> optionsAccessor,
        IPasswordHasher<User> passwordHasher,
        IEnumerable<IUserValidator<User>> userValidators,
        IEnumerable<IPasswordValidator<User>> passwordValidators,
        ILookupNormalizer keyNormalizer,
        IdentityErrorDescriber errors,
        IServiceProvider services,
        ILogger<UserManager<User>> logger)
        : base(store, optionsAccessor, passwordHasher, userValidators, passwordValidators, keyNormalizer, errors, services, logger)
    {
    }

    public override async Task<IdentityResult> CreateAsync(User user)
    {
        var result = await base.CreateAsync(user);
        if (!result.Succeeded) return result;

        return await AddToRoleAsync(user, AppRoles.Student);
    }
}
