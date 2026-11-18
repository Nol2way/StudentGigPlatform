using StudentGigPlatform.Models;

namespace StudentGigPlatform.Services;

/// <summary>The money balance of one user (Test Money; credits are read through IGigService).</summary>
public sealed record WalletBalances(decimal TestBalance);

/// <summary>One ledger row as shown on the wallet page (a DTO, so views never receive EF entities).</summary>
public sealed record WalletEntry(
    DateTime CreatedAt, CurrencyType Currency, WalletTransactionType Type, decimal Amount, int? GigId, string? Description);

/// <summary>
/// The user-facing wallet: the Test Money balance, its ledger, and the Test Money self top-up.
/// This is the ONLY payment interface controllers may depend on: nothing in it can move escrow money.
/// </summary>
public interface IPaymentService
{
    Task<WalletBalances> GetBalancesAsync(string userId, CancellationToken ct = default);

    /// <summary>The user's latest ledger rows, newest first.</summary>
    Task<IReadOnlyList<WalletEntry>> GetHistoryAsync(string userId, int take = 50, CancellationToken ct = default);

    /// <summary>
    /// Testing aid: adds <paramref name="amount"/> Test Money to the user's own TestBalance instantly,
    /// with no payment gateway involved. Returns the new TestBalance.
    /// </summary>
    Task<ServiceResult<decimal>> TopUpTestMoneyAsync(string userId, decimal amount, CancellationToken ct = default);
}

/// <summary>
/// The money side of escrow. Used ONLY by <see cref="IGigTransactionService"/>, which owns the gig's
/// state machine (Open -> InProgress -> Completed/Cancelled) and calls these methods inside its own
/// database transaction, so the status change and the money movement commit or roll back together.
///
/// WHY a separate interface? Release/Refund create money in a wallet. If they lived on IPaymentService,
/// any controller that injects the wallet service could mint money with one call. Keeping them apart
/// means a controller simply has no reference to them (interface segregation used as a security boundary).
///
/// Every method re-checks itself against the gig row, so a wrong caller fails loudly instead of paying:
///   - it must run inside the caller's open transaction (it never starts its own),
///   - currency and amount must equal the gig's own Currency and Reward,
///   - the user must be the gig's requester (hold/refund) or provider (release),
///   - the gig must already be in the matching status (Open / Cancelled / Completed),
///   - and the database allows at most ONE hold and ONE payout row per gig (unique filtered indexes).
/// </summary>
public interface IMoneyEscrow
{
    /// <summary>Moves money from the requester's wallet of <paramref name="currency"/> into escrow. Fails if funds are insufficient.</summary>
    Task<ServiceResult> HoldEscrowAsync(string requesterId, int gigId, CurrencyType currency, decimal amount, CancellationToken ct = default);

    /// <summary>Pays escrowed money to the provider's wallet of the same currency.</summary>
    Task<ServiceResult> ReleaseEscrowAsync(string providerId, int gigId, CurrencyType currency, decimal amount, string description, CancellationToken ct = default);

    /// <summary>Returns escrowed money to the requester's wallet of the same currency.</summary>
    Task<ServiceResult> RefundEscrowAsync(string requesterId, int gigId, CurrencyType currency, decimal amount, string description, CancellationToken ct = default);
}
