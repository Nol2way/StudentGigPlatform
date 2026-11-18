using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using StudentGigPlatform.Models;

namespace StudentGigPlatform.Areas.Identity.Pages.Account.Manage;

/// <summary>
/// Replaces the Identity UI package's page model for "Delete personal data".
///
/// WHY replace it? The package's version throws an exception when UserManager.DeleteAsync fails,
/// so a student with gig history got a 500 error page. This version shows the reason as a normal
/// validation message. The rule itself lives in ApplicationUserManager.DeleteAsync, not here.
/// </summary>
[Authorize]
public class DeleteAccountModel : PageModel
{
    private readonly UserManager<User> _users;
    private readonly SignInManager<User> _signIn;
    private readonly ILogger<DeleteAccountModel> _logger;
    private readonly IStringLocalizer<SharedResource> _L;

    public DeleteAccountModel(UserManager<User> users, SignInManager<User> signIn,
        ILogger<DeleteAccountModel> logger, IStringLocalizer<SharedResource> localizer)
    {
        _users = users;
        _signIn = signIn;
        _logger = logger;
        _L = localizer;
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public class InputModel
    {
        [DataType(DataType.Password)]
        [Display(Name = "Password")]
        public string? Password { get; set; }
    }

    /// <summary>False for accounts that only use an external login and so have no password to confirm.</summary>
    public bool RequirePassword { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await _users.GetUserAsync(User);
        if (user is null) return NotFound();

        RequirePassword = await _users.HasPasswordAsync(user);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var user = await _users.GetUserAsync(User);
        if (user is null) return NotFound();

        // Re-authenticate before a destructive action: a stolen session alone must not be enough.
        RequirePassword = await _users.HasPasswordAsync(user);
        if (RequirePassword && !await _users.CheckPasswordAsync(user, Input.Password ?? string.Empty))
        {
            ModelState.AddModelError(string.Empty, _L["Incorrect password."]);
            return Page();
        }

        var result = await _users.DeleteAsync(user);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
                ModelState.AddModelError(string.Empty, error.Description);
            return Page();
        }

        await _signIn.SignOutAsync();
        _logger.LogInformation("User {UserId} deleted their own account", user.Id);
        return Redirect("~/");
    }
}
