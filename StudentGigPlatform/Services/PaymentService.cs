using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using StudentGigPlatform.Models;

namespace StudentGigPlatform.Services;

/// <summary>
/// Test Money wallet and the money side of escrow.
///
/// 1. SEPARATION FROM CREDITS
///    Test Money lives in its own column (User.TestBalance) and every ledger row is tagged with its
///    CurrencyType. All balance changes go through ONE method, <see cref="AdjustBalanceAsync"/>, whose
///    switch names the column explicitly. A gig's escrow is always held, released and refunded in the
///    gig's own currency, so credits and Test Money can never flow into each other.
///
/// 2. ACID WITH EF CORE TRANSACTIONS (same approach as GigTransactionService)
///    A - every operation runs in one IDbContextTransaction: the balance UPDATE and its ledger INSERT
///        commit together or not at all.
///    C - DB check constraints forbid negative balances, whatever the application code does.
///    I - the "enough funds?" check is inside the UPDATE's WHERE clause (atomic compare-and-swap), so two
///        concurrent debits cannot both see the old balance and overspend ("double spending").
///    D - CommitAsync returns only after the database has persisted the changes.
/// </summary>
public class PaymentService : IPaymentService, IMoneyEscrow
{
    /// <summary>Upper bound for one wallet: far below decimal(18,2)'s limit, so a balance can never overflow.</summary>
    public const decimal MaxBalance = 1_000_000_000m;

    private readonly ApplicationDbContext _db;
    private readonly PaymentOptions _options;
    private readonly ILogger<PaymentService> _logger;

    public PaymentService(ApplicationDbContext db, IOptions<PaymentOptions> options, ILogger<PaymentService> logger)
    {
        _db = db;
        _options = options.Value;
        _logger = logger;
    }

    // ======================================================================= Queries

    public async Task<WalletBalances> GetBalancesAsync(string userId, CancellationToken ct = default) =>
        await _db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new WalletBalances(u.TestBalance))
            .FirstOrDefaultAsync(ct)
        ?? new WalletBalances(0m);

    public async Task<IReadOnlyList<WalletEntry>> GetHistoryAsync(string userId, int take = 50, CancellationToken ct = default) =>
        await _db.TransactionHistories.AsNoTracking()
            .Where(t => t.UserId == userId)
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
            .Take(Math.Clamp(take, 1, 200))
            .Select(t => new WalletEntry(t.CreatedAt, t.Currency, t.Type, t.Amount, t.GigId, t.Description))
            .ToListAsync(ct);

    // ======================================================================= Self top-up (Test Money only)

    public Task<ServiceResult<decimal>> TopUpTestMoneyAsync(string userId, decimal amount, CancellationToken ct = default) =>
        InTransactionAsync(async () =>
        {
            // Defence in depth: the form validates too, but the service must not rely on its caller.
            if (!_options.AllowTestMoneyTopUp)
                return ServiceResult<decimal>.Fail("Test Money top-up is disabled on this server.");
            if (!IsValidAmount(amount) || amount > _options.MaxTestTopUp)
                return ServiceResult<decimal>.Fail("Top-up amount must be between {0} and {1} Baht, with at most 2 decimal places.",
                    0.01m, _options.MaxTestTopUp);

            // The currency is hard-coded here, NOT taken from the request.
            var rows = await AdjustBalanceAsync(userId, CurrencyType.TestMoney, amount, ct);
            if (rows == 0)
                return ServiceResult<decimal>.Fail("Your Test Money balance is too high to top up further.");

            AddLedgerEntry(userId, null, CurrencyType.TestMoney, WalletTransactionType.TopUp, amount, "Test Money self top-up");

            // Read inside the transaction: this is exactly the balance our UPDATE produced.
            var newBalance = await _db.Users.Where(u => u.Id == userId).Select(u => u.TestBalance).FirstAsync(ct);

            _logger.LogInformation("User {UserId} topped up {Amount} Test Money", userId, amount);
            return ServiceResult<decimal>.Ok(newBalance);
        }, ct);

    // ======================================================================= Escrow (money side)

    public Task<ServiceResult> HoldEscrowAsync(string requesterId, int gigId, CurrencyType currency, decimal amount, CancellationToken ct = default) =>
        InCallersTransactionAsync(async () =>
        {
            if (!Enum.IsDefined(currency)) return ServiceResult.Fail("Unknown currency.");
            if (!IsValidAmount(amount)) return ServiceResult.Fail("Amount must be positive, with at most 2 decimal places.");
            await EnsureMatchesGigAsync(gigId, requesterId, GigRole.Requester, GigStatus.Open, currency, amount, ct);

            // A negative delta means "debit, but only if the wallet holds enough": the balance check is
            // part of the UPDATE itself, so it cannot be raced (see AdjustBalanceAsync).
            var rows = await AdjustBalanceAsync(requesterId, currency, -amount, ct);
            if (rows == 0)
                return ServiceResult.Fail("You don't have enough Test Money to post a gig worth {0} Baht.", amount);

            AddLedgerEntry(requesterId, gigId, currency, WalletTransactionType.EscrowHold, -amount, $"Escrow hold for gig #{gigId}");
            return ServiceResult.Ok();
        }, ct);

    public Task<ServiceResult> ReleaseEscrowAsync(string providerId, int gigId, CurrencyType currency, decimal amount, string description, CancellationToken ct = default) =>
        PayOutOfEscrowAsync(providerId, gigId, currency, amount, WalletTransactionType.EscrowRelease, description, ct);

    public Task<ServiceResult> RefundEscrowAsync(string requesterId, int gigId, CurrencyType currency, decimal amount, string description, CancellationToken ct = default) =>
        PayOutOfEscrowAsync(requesterId, gigId, currency, amount, WalletTransactionType.EscrowRefund, description, ct);

    private Task<ServiceResult> PayOutOfEscrowAsync(string userId, int gigId, CurrencyType currency, decimal amount,
        WalletTransactionType type, string description, CancellationToken ct) =>
        InCallersTransactionAsync(async () =>
        {
            if (!Enum.IsDefined(currency) || !IsValidAmount(amount))
                throw new ArgumentException($"Invalid escrow payout for gig {gigId}: {amount} {currency}.");

            // The caller has already moved the gig to its final status inside this transaction, so the
            // row must now say Completed (release, to the provider) or Cancelled (refund, to the requester).
            if (type == WalletTransactionType.EscrowRelease)
                await EnsureMatchesGigAsync(gigId, userId, GigRole.Provider, GigStatus.Completed, currency, amount, ct);
            else
                await EnsureMatchesGigAsync(gigId, userId, GigRole.Requester, GigStatus.Cancelled, currency, amount, ct);

            var rows = await AdjustBalanceAsync(userId, currency, amount, ct);

            // Escrowed money with no recipient would be "lost money". Throwing (rather than returning a
            // failure) aborts the WHOLE surrounding transaction, including the caller's gig status change.
            if (rows == 0)
                throw new InvalidOperationException($"Cannot pay escrow of gig {gigId} to user {userId}: user missing or wallet full.");

            AddLedgerEntry(userId, gigId, currency, type, amount, description);
            return ServiceResult.Ok();
        }, ct);

    // ======================================================================= Escrow self-checks

    private enum GigRole { Requester, Provider }

    /// <summary>
    /// Refuses (by throwing, which rolls back the caller's whole transaction) any escrow movement that does
    /// not match the gig exactly. WHY throw instead of returning a failure? A mismatch here is never a user
    /// mistake: it means a bug or a misuse of the API, and it must not be possible to "handle" it and
    /// commit the rest of the transaction anyway.
    ///
    /// This is what makes currency isolation independent of the caller: even if a future code path passed
    /// CurrencyType.TestMoney for a credits gig, the gig row says credits and nothing is paid.
    /// </summary>
    private async Task EnsureMatchesGigAsync(int gigId, string userId, GigRole role, GigStatus expectedStatus,
        CurrencyType currency, decimal amount, CancellationToken ct)
    {
        var gig = await _db.Gigs.AsNoTracking()
            .Where(g => g.Id == gigId)
            .Select(g => new { g.RequesterId, g.ProviderId, g.Status, g.Currency, g.Reward })
            .FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException($"Escrow refused: gig {gigId} does not exist.");

        var party = role == GigRole.Requester ? gig.RequesterId : gig.ProviderId;
        if (gig.Currency != currency || gig.Reward != amount || party != userId || gig.Status != expectedStatus)
            throw new InvalidOperationException(
                $"Escrow refused for gig {gigId}: expected {gig.Reward} {gig.Currency?.ToString() ?? "credits"} to the {role.ToString().ToLowerInvariant()} " +
                $"in status {expectedStatus}, got {amount} {currency} to {userId} while the gig is {gig.Status}.");
    }

    // ======================================================================= Core: the only code that changes a money balance

    /// <summary>
    /// Adds <paramref name="delta"/> (negative = debit) to exactly one wallet column with a single atomic SQL
    /// statement, and returns the number of rows changed (1 = done, 0 = refused).
    ///
    ///   UPDATE AspNetUsers SET TestBalance = TestBalance + @delta
    ///   WHERE Id = @user AND TestBalance + @delta >= 0 AND TestBalance + @delta <= @max
    ///
    /// WHY not "load the user, check the balance in C#, then save"?  Two simultaneous requests could both
    /// read 100, both pass the check and both spend it (a lost update). Here the check and the write are
    /// one statement, which the database executes atomically, so only one of them can succeed.
    ///
    /// WHY a switch?  Each branch names its column literally, so which wallet is touched is visible in the
    /// code, and an unknown currency value is refused instead of silently hitting some column.
    /// </summary>
    private Task<int> AdjustBalanceAsync(string userId, CurrencyType currency, decimal delta, CancellationToken ct)
    {
        var user = _db.Users.Where(u => u.Id == userId);
        return currency switch
        {
            CurrencyType.TestMoney => user
                .Where(u => u.TestBalance + delta >= 0m && u.TestBalance + delta <= MaxBalance)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.TestBalance, u => u.TestBalance + delta), ct),

            _ => throw new ArgumentOutOfRangeException(nameof(currency), currency, "Unknown currency.")
        };
    }

    /// <summary>Positive and exact to the satang (2 decimal places); rejects e.g. 0, -5 or 10.001.</summary>
    private static bool IsValidAmount(decimal amount) => amount > 0m && decimal.Round(amount, 2) == amount;

    private void AddLedgerEntry(string userId, int? gigId, CurrencyType currency, WalletTransactionType type, decimal amount, string description) =>
        _db.TransactionHistories.Add(new TransactionHistory
        {
            UserId = userId,
            GigId = gigId,
            Currency = currency,
            Type = type,
            Amount = amount,
            Description = description,
            CreatedAt = DateTime.UtcNow
        });

    // ======================================================================= Transaction infrastructure

    /// <summary>
    /// Escrow-only wrapper: runs <paramref name="work"/> INSIDE the caller's open transaction and never
    /// starts one of its own. Called outside a transaction it throws, because an escrow movement that
    /// commits on its own (without the gig's status change) is exactly how money gets duplicated or lost.
    /// </summary>
    private async Task<ServiceResult> InCallersTransactionAsync(Func<Task<ServiceResult>> work, CancellationToken ct)
    {
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Escrow movements must run inside the gig's transaction (GigTransactionService).");

        var result = await work();
        // Flush our ledger row into the caller's transaction; it becomes permanent only when the caller
        // commits. A second hold/payout for the same gig violates a unique index here and throws.
        if (result.Succeeded) await _db.SaveChangesAsync(ct);
        return result;
    }

    /// <summary>
    /// Wallet operations that stand alone (the self top-up): begin our own transaction, ROLLBACK on a
    /// business failure or exception, COMMIT on success. (Escrow uses InCallersTransactionAsync instead:
    /// it joins GigTransactionService's transaction, which is possible because both services are Scoped
    /// and share the request's single DbContext.)
    ///
    /// The execution strategy makes EF retry the WHOLE transaction as one block if connection resiliency
    /// is enabled (SQL Server/Azure), never half of it.
    /// </summary>
    private async Task<TResult> InTransactionAsync<TResult>(Func<Task<TResult>> work, CancellationToken ct)
        where TResult : ServiceResult
    {
        // A top-up must commit on its own; joining someone else's transaction would let their rollback
        // silently undo it (or let it commit half of their work).
        if (_db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Wallet top-ups run in their own transaction.");

        var strategy = _db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction = await _db.Database.BeginTransactionAsync(ct);
            try
            {
                var result = await work();
                if (!result.Succeeded)
                {
                    await transaction.RollbackAsync(ct);    // business rule violated -> undo everything
                    _db.ChangeTracker.Clear();
                    return result;
                }

                await _db.SaveChangesAsync(ct);             // INSERT the ledger row (still uncommitted)
                await transaction.CommitAsync(ct);          // balance + ledger become visible together
                return result;
            }
            catch
            {
                _db.ChangeTracker.Clear();                  // disposing the uncommitted transaction rolls it back
                throw;
            }
        });
    }
}
