using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using StudentGigPlatform.Services;

namespace StudentGigPlatform.ViewComponents;

/// <summary>
/// Navbar wallet badge.
/// WHY a ViewComponent? The layout is shared by every page; a ViewComponent lets it display live
/// data through a service, without putting service or database calls inside the .cshtml.
/// </summary>
public class CreditBalanceViewComponent(IGigTransactionService transactions) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var userId = UserClaimsPrincipal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return Content(string.Empty);

        return View(await transactions.GetBalanceAsync(userId, HttpContext.RequestAborted));
    }
}
