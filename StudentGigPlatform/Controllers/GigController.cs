using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using StudentGigPlatform.Models;
using StudentGigPlatform.Services;
using StudentGigPlatform.ViewModels;

namespace StudentGigPlatform.Controllers;

/// <summary>
/// Thin controller: translate HTTP into service calls and service results into views or redirects.
///
/// WHY keep controllers thin?
///   Business rules written here could only be reached over HTTP and would be hard to unit test.
///   Inside services they are reusable (the SignalR hub uses ChatService too) and testable.
///
/// Patterns used:
///   - [Authorize(Roles = Student)]: only students may post, apply or chat (role-based access control).
///   - [AutoValidateAntiforgeryToken]: every POST must carry a token from our own form (CSRF protection).
///   - Post/Redirect/Get: after a POST we redirect, so refreshing the page can't resubmit a payment.
/// </summary>
[Authorize(Roles = AppRoles.Student)]
[AutoValidateAntiforgeryToken]
public class GigController : Controller
{
    private readonly IGigService _gigs;
    private readonly IGigTransactionService _transactions;
    private readonly IChatService _chat;
    private readonly IStringLocalizer<SharedResource> _L;

    // WHY constructor injection? The DI container (configured in Program.cs) supplies the
    // implementations, so the controller never news-up its dependencies (loose coupling).
    public GigController(IGigService gigs, IGigTransactionService transactions, IChatService chat,
        IStringLocalizer<SharedResource> localizer)
    {
        _gigs = gigs;
        _transactions = transactions;
        _chat = chat;
        _L = localizer;
    }

    /// <summary>The signed-in user's id, read from the auth cookie's claims. Never accepted from form data.</summary>
    private string CurrentUserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private string? CurrentUserIdOrNull => User.FindFirstValue(ClaimTypes.NameIdentifier);

    // GET /Gig?search=essay&scope=mine
    [AllowAnonymous]
    [HttpGet]
    public async Task<IActionResult> Index(string? search, string? scope, CancellationToken ct) =>
        View(await _gigs.GetGigListAsync(CurrentUserIdOrNull, search, scope, ct));

    // GET /Gig/Details/5
    [AllowAnonymous]
    [HttpGet]
    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var model = await _gigs.GetGigDetailsAsync(id, CurrentUserIdOrNull, ct);
        return model is null ? NotFound() : View(model);
    }

    // GET /Gig/Create
    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken ct) =>
        View(await _gigs.GetCreateFormAsync(CurrentUserId, ct));

    // POST /Gig/Create: inserts the gig and holds escrow (one DB transaction)
    [HttpPost]
    public async Task<IActionResult> Create(CreateGigViewModel model, CancellationToken ct)
    {
        // Server-side validation of the ViewModel's data annotations. Client-side validation
        // is only a convenience because it can be bypassed.
        if (!ModelState.IsValid)
            return await RedisplayCreate(model, ct);

        var result = await _transactions.CreateGigWithEscrowAsync(model, CurrentUserId, ct);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Error!);
            return await RedisplayCreate(model, ct);
        }

        TempData["Success"] = _L["Gig posted. {0} credits are held in escrow until the work is completed.", model.Reward].Value;
        return RedirectToAction(nameof(Details), new { id = result.Value });
    }

    // POST /Gig/Apply
    [HttpPost]
    public async Task<IActionResult> Apply([Bind(Prefix = "ApplyForm")] ApplyGigViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = _L["Your message is too long (max 1000 characters)."].Value;
            return RedirectToAction(nameof(Details), new { id = model.GigId });
        }

        var result = await _gigs.ApplyAsync(model, CurrentUserId, ct);
        SetFlash(result, _L["Application sent! You'll be able to chat once the requester accepts you."]);
        return RedirectToAction(nameof(Details), new { id = model.GigId });
    }

    // POST /Gig/Accept/12 (12 = application id): Open -> In Progress
    [HttpPost]
    public async Task<IActionResult> Accept(int id, int gigId, CancellationToken ct)
    {
        var result = await _transactions.AcceptApplicationAsync(id, CurrentUserId, ct);
        SetFlash(result, _L["Applicant accepted. The chat is now open."]);
        return RedirectToAction(nameof(Details), new { id = result.Succeeded ? result.Value : gigId });
    }

    // POST /Gig/Complete/5: In Progress -> Completed, releases escrow (one DB transaction)
    [HttpPost]
    public async Task<IActionResult> Complete(int id, CancellationToken ct)
    {
        var result = await _transactions.CompleteGigAsync(id, CurrentUserId, ct);
        SetFlash(result, _L["Gig completed. Credits have been released to the provider."]);
        return RedirectToAction(nameof(Details), new { id });
    }

    // POST /Gig/Cancel/5: Open -> Cancelled, refunds escrow (one DB transaction)
    [HttpPost]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        var result = await _transactions.CancelGigAsync(id, CurrentUserId, ct);
        SetFlash(result, _L["Gig cancelled. Your credits have been refunded."]);
        return RedirectToAction(nameof(Details), new { id });
    }

    // GET /Gig/Chat/5
    [HttpGet]
    public async Task<IActionResult> Chat(int id, CancellationToken ct)
    {
        var model = await _chat.GetChatAsync(id, CurrentUserId, ct);
        // Null = not a participant, or the gig hasn't been accepted yet (chat still locked).
        return model is null ? Forbid() : View(model);
    }

    private async Task<IActionResult> RedisplayCreate(CreateGigViewModel model, CancellationToken ct)
    {
        model.AvailableCredits = (await _gigs.GetCreateFormAsync(CurrentUserId, ct)).AvailableCredits;
        return View(nameof(Create), model);
    }

    private void SetFlash(ServiceResult result, string successMessage)
    {
        if (result.Succeeded) TempData["Success"] = successMessage;
        else TempData["Error"] = result.Error;
    }
}
