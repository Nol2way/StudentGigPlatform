using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using StudentGigPlatform.Models;

namespace StudentGigPlatform.Services;

/// <summary>
/// Extends Identity's UserManager so that EVERY new account gets the "Student" role, and so that
/// an account with gig or credit history can never be deleted.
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
        ILogger<UserManager<User>> logger,
        ApplicationDbContext db,
        IStringLocalizer<SharedResource> localizer)
        : base(store, optionsAccessor, passwordHasher, userValidators, passwordValidators, keyNormalizer, errors, services, logger)
    {
        _db = db;
        _L = localizer;
    }

    private readonly ApplicationDbContext _db;
    private readonly IStringLocalizer<SharedResource> _L;

    public override async Task<IdentityResult> CreateAsync(User user)
    {
        var result = await base.CreateAsync(user);
        if (!result.Succeeded) return result;

        return await AddToRoleAsync(user, AppRoles.Student);
    }

    /// <summary>
    /// Refuses to delete a user who has ever posted, applied to, worked on or chatted in a gig.
    ///
    /// WHY? Gigs, applications, ledger rows and messages reference the user with ON DELETE RESTRICT,
    /// so the database would reject the delete anyway and the page would crash with a 500 error.
    /// And the rule is right in itself: deleting such a user would erase one side of the credit
    /// ledger (and any credits they hold in escrow), breaking the audit trail. Returning a failed
    /// IdentityResult turns the crash into a normal validation message.
    /// </summary>
    public override async Task<IdentityResult> DeleteAsync(User user)
    {
        var hasHistory =
            await _db.Gigs.AnyAsync(g => g.RequesterId == user.Id || g.ProviderId == user.Id) ||
            await _db.GigApplications.AnyAsync(a => a.ApplicantId == user.Id) ||
            await _db.CreditTransactions.AnyAsync(t => t.UserId == user.Id) ||
            // The money ledger is audit history too (and also references the user with ON DELETE RESTRICT).
            // Forgetting it here let a student who had only topped up Test Money crash the page with a 500.
            await _db.TransactionHistories.AnyAsync(t => t.UserId == user.Id) ||
            await _db.ChatMessages.AnyAsync(m => m.SenderId == user.Id) ||
            await _db.GigAttachments.AnyAsync(a => a.UploaderId == user.Id);

        if (hasHistory)
            return IdentityResult.Failed(new IdentityError
            {
                Code = "UserHasGigHistory",
                Description = _L["This account has gig or credit history, so it can't be deleted. Please contact an administrator."]
            });

        return await base.DeleteAsync(user);
    }
}
