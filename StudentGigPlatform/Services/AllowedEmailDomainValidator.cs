using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using StudentGigPlatform.Models;

namespace StudentGigPlatform.Services;

/// <summary>
/// Rejects sign-ups (and email changes) whose address is outside the configured university domains.
///
/// WHY an IUserValidator instead of a check in the Register page?
///   Identity runs every IUserValidator inside UserManager.CreateAsync AND UpdateAsync, so the rule
///   also covers "register with a valid address, then change it" and any future code that creates users.
/// </summary>
public class AllowedEmailDomainValidator : IUserValidator<User>
{
    private readonly RegistrationOptions _options;
    private readonly IStringLocalizer<SharedResource> _L;

    public AllowedEmailDomainValidator(IOptions<RegistrationOptions> options, IStringLocalizer<SharedResource> localizer)
    {
        _options = options.Value;
        _L = localizer;
    }

    public Task<IdentityResult> ValidateAsync(UserManager<User> manager, User user)
    {
        var allowed = _options.AllowedEmailDomains;
        if (allowed.Length == 0) return Task.FromResult(IdentityResult.Success);

        // No '@' means there is no domain part at all: never treat the whole text as a domain.
        var email = user.Email ?? string.Empty;
        var at = email.LastIndexOf('@');
        var domain = at < 0 ? string.Empty : email[(at + 1)..];

        // Exact match or a real sub-domain. Checking EndsWith("." + allowed) rather than
        // EndsWith(allowed) matters: otherwise "evil-university.ac.th" would pass for "university.ac.th".
        var ok = domain.Length > 0 && allowed.Any(a =>
            domain.Equals(a, StringComparison.OrdinalIgnoreCase) ||
            domain.EndsWith("." + a, StringComparison.OrdinalIgnoreCase));

        return Task.FromResult(ok
            ? IdentityResult.Success
            : IdentityResult.Failed(new IdentityError
            {
                Code = "EmailDomainNotAllowed",
                Description = _L["Only these email domains can be used: {0}.", string.Join(", ", allowed)]
            }));
    }
}
