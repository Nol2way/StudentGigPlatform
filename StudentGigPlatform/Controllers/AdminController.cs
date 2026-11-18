using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using StudentGigPlatform.Models;
using StudentGigPlatform.Services;
using StudentGigPlatform.ViewModels;

namespace StudentGigPlatform.Controllers;

/// <summary>
/// Admin dashboard.
///
/// WHY [Authorize(Roles = "Admin")] on the class?
///   Declarative, role-based access control applied to every action at once: a new action added
///   later is protected by default. Hiding the menu link is only cosmetic; this attribute is the
///   real security boundary. Non-admins get 403 Forbidden, anonymous users are sent to login.
/// </summary>
[Authorize(Roles = AppRoles.Admin)]
[AutoValidateAntiforgeryToken]
public class AdminController : Controller
{
    private readonly IAdminService _admin;
    private readonly IGigTransactionService _transactions;
    private readonly IStringLocalizer<SharedResource> _L;

    public AdminController(IAdminService admin, IGigTransactionService transactions, IStringLocalizer<SharedResource> localizer)
    {
        _admin = admin;
        _transactions = transactions;
        _L = localizer;
    }

    // GET /Admin
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct) =>
        View(await _admin.GetDashboardAsync(ct));

    // POST /Admin/Resolve/5?payProvider=true
    // Dispute resolution for a gig stuck In Progress: pay the provider or refund the requester.
    // WHY does this exist? Only the requester can complete a gig and only the provider can withdraw,
    // so if one of them disappears the credits would stay in escrow forever without a third party.
    [HttpPost]
    public async Task<IActionResult> Resolve(int id, bool payProvider, CancellationToken ct)
    {
        var adminId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _transactions.ResolveDisputeAsync(id, payProvider, adminId, ct);

        if (result.Succeeded)
            TempData["Success"] = payProvider
                ? _L["Gig #{0} resolved: credits released to the provider.", id].Value
                : _L["Gig #{0} resolved: credits refunded to the requester.", id].Value;
        else
            TempData["Error"] = result.LocalizedError(_L);

        return RedirectToAction(nameof(Index));
    }

    // POST /Admin/Grant
    // Issues new credits to a student. New accounts start at 0, so this is how credits enter the
    // system: an admin decides who gets them, and every grant is written to the ledger.
    [HttpPost]
    public async Task<IActionResult> Grant(GrantCreditsViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).FirstOrDefault();
            return RedirectToAction(nameof(Index));
        }

        var grantedBy = User.Identity?.Name ?? User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var result = await _transactions.GrantCreditsAsync(model.Email, model.Amount, grantedBy, ct);

        if (result.Succeeded)
            TempData["Success"] = _L["Granted {0} credits to {1}.", model.Amount, model.Email.Trim()].Value;
        else
            TempData["Error"] = result.LocalizedError(_L);

        return RedirectToAction(nameof(Index));
    }
}
