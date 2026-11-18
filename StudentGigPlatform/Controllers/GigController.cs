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
///   - One-time form token (ISubmissionGuard): a double-click on "Post gig" can't create two gigs.
/// </summary>
[Authorize(Roles = AppRoles.Student)]
[AutoValidateAntiforgeryToken]
public class GigController : Controller
{
    private readonly IGigService _gigs;
    private readonly IGigTransactionService _transactions;
    private readonly IChatService _chat;
    private readonly ISubmissionGuard _submissions;
    private readonly IAttachmentService _attachments;
    private readonly IBookmarkService _bookmarks;
    private readonly IStringLocalizer<SharedResource> _L;

    /// <summary>Upper bound for a whole upload request (5 files x 5 MB plus form fields). Kestrel refuses
    /// anything bigger before it reaches our code; the per-file rules live in AttachmentService.</summary>
    private const long MaxUploadRequestBytes = 30 * 1024 * 1024;

    // WHY constructor injection? The DI container (configured in Program.cs) supplies the
    // implementations, so the controller never news-up its dependencies (loose coupling).
    public GigController(IGigService gigs, IGigTransactionService transactions, IChatService chat,
        ISubmissionGuard submissions, IAttachmentService attachments, IBookmarkService bookmarks,
        IStringLocalizer<SharedResource> localizer)
    {
        _submissions = submissions;
        _attachments = attachments;
        _bookmarks = bookmarks;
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
        if (model is null) return NotFound();
        model.Attachments = await _attachments.GetForGigAsync(id, CurrentUserIdOrNull, ct);
        return View(model);
    }

    // GET /Gig/Create
    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken ct)
    {
        var model = await _gigs.GetCreateFormAsync(CurrentUserId, ct);
        model.SubmissionToken = _submissions.NewToken();   // spent by the POST below, exactly once
        return View(model);
    }

    // POST /Gig/Create: inserts the gig and holds escrow (one DB transaction), then stores any attachments
    [HttpPost]
    [RequestSizeLimit(MaxUploadRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadRequestBytes)]
    public async Task<IActionResult> Create(CreateGigViewModel model, CancellationToken ct)
    {
        // Server-side validation of the ViewModel's data annotations. Client-side validation
        // is only a convenience because it can be bypassed.
        if (!ModelState.IsValid)
            return await RedisplayCreate(model, ct);

        // Check the files BEFORE any money moves: a rejected file must not leave a posted gig behind.
        var uploads = ToUploads(model.Attachments);
        if (uploads.Count > 0)
        {
            var check = await _attachments.ValidateAsync(uploads, 0, ct);
            if (!check.Succeeded)
            {
                ModelState.AddModelError(nameof(CreateGigViewModel.Attachments), check.LocalizedError(_L));
                return await RedisplayCreate(model, ct);
            }
        }

        // Idempotency: the form's one-time token can be spent once. A double-click or a replayed
        // POST arrives with a token that is already used and must not debit the credits again.
        if (!SubmissionGuard.IsWellFormed(model.SubmissionToken))
        {
            ModelState.AddModelError(string.Empty, _L["This form has expired. Please submit it again."]);
            return await RedisplayCreate(model, ct);
        }
        if (!_submissions.TryBegin(CurrentUserId, model.SubmissionToken))
        {
            TempData["Error"] = _L["This form was already submitted. Check your gigs below before posting again."].Value;
            return RedirectToAction(nameof(Index), new { scope = GigListViewModel.ScopeMine });
        }

        ServiceResult<int> result;
        try
        {
            // Map the form's ViewModel to the service's command: the service layer never sees UI types.
            var command = new CreateGigCommand(model.Title, model.Description, model.Category, model.Reward, model.Currency);
            result = await _transactions.CreateGigWithEscrowAsync(command, CurrentUserId, ct);
        }
        catch
        {
            _submissions.Release(CurrentUserId, model.SubmissionToken);   // nothing was saved: allow a retry
            throw;
        }

        if (!result.Succeeded)
        {
            _submissions.Release(CurrentUserId, model.SubmissionToken);
            ModelState.AddModelError(string.Empty, result.LocalizedError(_L));
            return await RedisplayCreate(model, ct);
        }

        TempData["Success"] = _L["Gig posted. {0} {1} are held in escrow until the work is completed.",
            model.Reward, _L[CurrencyDisplay.UnitKey(model.Currency)]].Value;

        if (uploads.Count > 0)
        {
            // The gig and its escrow are already committed; a failure here only loses the files,
            // and the user can add them again from the details page.
            var upload = await _attachments.UploadAsync(result.Value, CurrentUserId, uploads, ct);
            if (!upload.Succeeded) TempData["Error"] = upload.LocalizedError(_L);
        }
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

        var result = await _gigs.ApplyAsync(new ApplyToGigCommand(model.GigId, model.Message), CurrentUserId, ct);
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
        SetFlash(result, _L["Gig completed. The reward has been released to the provider."]);
        return RedirectToAction(nameof(Details), new { id });
    }

    // POST /Gig/Cancel/5: Open -> Cancelled, refunds escrow (one DB transaction)
    [HttpPost]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct)
    {
        var result = await _transactions.CancelGigAsync(id, CurrentUserId, ct);
        SetFlash(result, _L["Gig cancelled. The reward has been refunded to you."]);
        return RedirectToAction(nameof(Details), new { id });
    }

    // POST /Gig/Withdraw/5: In Progress -> Cancelled, the provider gives up and the requester is refunded
    [HttpPost]
    public async Task<IActionResult> Withdraw(int id, CancellationToken ct)
    {
        var result = await _transactions.WithdrawAsync(id, CurrentUserId, ct);
        SetFlash(result, _L["You withdrew from this gig. The reward was refunded to the requester."]);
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

    // ========================================================== Attachments (files & images)

    // POST /Gig/UploadAttachments/5
    [HttpPost]
    [RequestSizeLimit(MaxUploadRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadRequestBytes)]
    public async Task<IActionResult> UploadAttachments(int id, List<IFormFile> files, CancellationToken ct)
    {
        var result = await _attachments.UploadAsync(id, CurrentUserId, ToUploads(files), ct);
        SetFlash(result, _L["{0} file(s) uploaded.", result.Value]);
        return RedirectToAction(nameof(Details), null, new { id }, "attachments");
    }

    // POST /Gig/DeleteAttachment/12 (12 = attachment id)
    [HttpPost]
    public async Task<IActionResult> DeleteAttachment(int id, int gigId, CancellationToken ct)
    {
        var result = await _attachments.DeleteAsync(id, CurrentUserId, ct);
        SetFlash(result, _L["File deleted."]);
        return RedirectToAction(nameof(Details), null, new { id = result.Succeeded ? result.Value : gigId }, "attachments");
    }

    // GET /Gig/Attachment/12            -> images open inline (used by <img src>)
    // GET /Gig/Attachment/12?download=true -> always "Save as..."
    // Anonymous like the details page; the service hides the provider's files from non-participants.
    [AllowAnonymous]
    [HttpGet]
    public async Task<IActionResult> Attachment(int id, bool download, CancellationToken ct)
    {
        var file = await _attachments.GetFileAsync(id, CurrentUserIdOrNull, ct);
        if (file is null) return NotFound();

        // nosniff: the browser must trust our Content-Type and never "guess" that a file is HTML/script.
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Content-Security-Policy"] = "default-src 'none'; img-src 'self'; style-src 'unsafe-inline'; sandbox";

        // Only images are shown inline; every other type is forced to download.
        return file.IsImage && !download
            ? PhysicalFile(file.PhysicalPath, file.ContentType, enableRangeProcessing: true)
            : PhysicalFile(file.PhysicalPath, file.ContentType, file.DownloadName, enableRangeProcessing: true);
    }

    // ========================================================== Bookmarks

    // POST /Gig/Bookmark/5: save or unsave a gig, then go back to the page the user came from
    [HttpPost]
    public async Task<IActionResult> Bookmark(int id, string? returnUrl, CancellationToken ct)
    {
        var result = await _bookmarks.ToggleAsync(id, CurrentUserId, ct);
        if (result.Succeeded)
            TempData["Success"] = result.Value ? _L["Gig saved to your bookmarks."].Value : _L["Gig removed from your bookmarks."].Value;
        else
            TempData["Error"] = result.LocalizedError(_L);

        // Url.IsLocalUrl blocks open redirects (returnUrl=https://evil.example).
        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)) return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(Details), new { id });
    }

    private static List<FileUpload> ToUploads(IEnumerable<IFormFile>? files) =>
        (files ?? Enumerable.Empty<IFormFile>())
            .Where(f => f is not null && !string.IsNullOrEmpty(f.FileName))
            .Select(f => new FileUpload(f.FileName, f.Length, f.OpenReadStream))
            .ToList();

    private async Task<IActionResult> RedisplayCreate(CreateGigViewModel model, CancellationToken ct)
    {
        var balances = await _gigs.GetCreateFormAsync(CurrentUserId, ct);
        model.AvailableCredits = balances.AvailableCredits;
        model.AvailableTestMoney = balances.AvailableTestMoney;

        // Keep a still-valid token (it was never spent, or was released); otherwise issue a new one.
        // ModelState must be cleared for the field or the tag helper would re-render the posted value.
        if (!SubmissionGuard.IsWellFormed(model.SubmissionToken))
        {
            model.SubmissionToken = _submissions.NewToken();
            ModelState.Remove(nameof(CreateGigViewModel.SubmissionToken));
        }
        return View(nameof(Create), model);
    }

    private void SetFlash(ServiceResult result, string successMessage)
    {
        if (result.Succeeded) TempData["Success"] = successMessage;
        else TempData["Error"] = result.LocalizedError(_L);   // services return a key; the UI picks the language
    }
}
