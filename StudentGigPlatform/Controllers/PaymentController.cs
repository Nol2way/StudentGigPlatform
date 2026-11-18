using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using StudentGigPlatform.Models;
using StudentGigPlatform.Services;
using StudentGigPlatform.ViewModels;

namespace StudentGigPlatform.Controllers;

/// <summary>
/// The user's money wallet: view the Test Money balance and its ledger, and top it up.
///
/// Security notes:
///   - The user id always comes from the auth cookie, never from the form, so a user can only ever
///     see and top up their OWN wallet (no IDOR).
///   - The top-up action has no currency parameter. It calls TopUpTestMoneyAsync, which hard-codes
///     CurrencyType.TestMoney.
///   - [AutoValidateAntiforgeryToken] + Post/Redirect/Get, as in GigController.
/// </summary>
[Authorize(Roles = AppRoles.Student)]
[AutoValidateAntiforgeryToken]
public class PaymentController : Controller
{
    private readonly IPaymentService _payments;
    private readonly PaymentOptions _options;
    private readonly IStringLocalizer<SharedResource> _L;

    public PaymentController(IPaymentService payments, IOptions<PaymentOptions> options, IStringLocalizer<SharedResource> localizer)
    {
        _payments = payments;
        _options = options.Value;
        _L = localizer;
    }

    public const string TopUpRateLimitPolicy = "test-topup";

    private string CurrentUserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    // GET /Payment/Wallet
    [HttpGet]
    public async Task<IActionResult> Wallet(CancellationToken ct) =>
        View(await BuildWalletAsync(new TopUpTestMoneyViewModel { Amount = 100m }, ct));   // suggested value only

    // POST /Payment/TopUpTest: instantly adds Test Money (no payment gateway)
    // Rate-limited per user (Program.cs): Test Money is free, but each top-up writes a ledger row, so an
    // unthrottled script could grow the audit table without limit.
    [HttpPost]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(TopUpRateLimitPolicy)]
    public async Task<IActionResult> TopUpTest([Bind(Prefix = nameof(WalletViewModel.TopUpForm))] TopUpTestMoneyViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid)
            return View(nameof(Wallet), await BuildWalletAsync(model, ct));

        var result = await _payments.TopUpTestMoneyAsync(CurrentUserId, model.Amount!.Value, ct);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.LocalizedError(_L));
            return View(nameof(Wallet), await BuildWalletAsync(model, ct));
        }

        TempData["Success"] = _L["Added {0:N2} Baht of Test Money. New Test balance: {1:N2} Baht.", model.Amount, result.Value].Value;
        return RedirectToAction(nameof(Wallet));
    }

    private async Task<WalletViewModel> BuildWalletAsync(TopUpTestMoneyViewModel form, CancellationToken ct)
    {
        var balances = await _payments.GetBalancesAsync(CurrentUserId, ct);
        return new WalletViewModel
        {
            TestBalance = balances.TestBalance,
            History = await _payments.GetHistoryAsync(CurrentUserId, ct: ct),
            TestTopUpEnabled = _options.AllowTestMoneyTopUp,
            MaxTestTopUp = _options.MaxTestTopUp,
            TopUpForm = form
        };
    }
}
