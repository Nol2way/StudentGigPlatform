using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using StudentGigPlatform.Models;

namespace StudentGigPlatform.Services;

/// <summary>
/// Escrow engine of the platform.
///
/// HOW ACID IS ACHIEVED
///   A - Atomicity:   each public method wraps its work in ONE IDbContextTransaction. Any failure
///                    (business rule or exception) rolls back every write made so far.
///   C - Consistency: DB check constraints (CreditBalance >= 0, Reward > 0) plus guarded state
///                    transitions (UPDATE ... WHERE Status = expected) keep data valid.
///   I - Isolation:   balance checks and status checks are done INSIDE the UPDATE statement itself
///                    ("compare-and-swap"), so two concurrent requests cannot both pass a check.
///   D - Durability:  CommitAsync() only returns once the database has persisted the changes.
///
/// WHY "Escrow"? The requester pays up front, so the provider is guaranteed to be paid if the
/// work is accepted, and the requester is guaranteed a refund if nobody is hired. The money sits
/// in the gig (sum of Rewards of Open/InProgress gigs) rather than in anyone's wallet.
///
/// EVERY WAY OUT OF ESCROW (a gig can never keep credits forever):
///   Open       -> Cancelled  requester cancels                      -> refund requester
///   InProgress -> Completed  requester confirms the work            -> pay provider
///   InProgress -> Cancelled  provider withdraws                     -> refund requester
///   InProgress -> Completed / Cancelled  admin resolves a dispute   -> pay provider / refund requester
/// </summary>
public class GigTransactionService : IGigTransactionService
{
    private readonly ApplicationDbContext _db;
    private readonly IMoneyEscrow _payments;
    private readonly ILogger<GigTransactionService> _logger;

    public GigTransactionService(ApplicationDbContext db, IMoneyEscrow payments, ILogger<GigTransactionService> logger)
    {
        _db = db;
        _payments = payments;
        _logger = logger;
    }

    public async Task<int> GetBalanceAsync(string userId, CancellationToken ct = default) =>
        await _db.Users.Where(u => u.Id == userId).Select(u => u.CreditBalance).FirstOrDefaultAsync(ct);

    // ======================================================================= 1. CREATE + HOLD ESCROW

    public Task<ServiceResult<int>> CreateGigWithEscrowAsync(CreateGigCommand command, string requesterId, CancellationToken ct = default) =>
        RunInTransactionAsync(async () =>
        {
            // Defence in depth: the form validates the reward too, but the service must not rely on
            // its caller (a future API or background job would skip the ViewModel's annotations).
            if (command.Reward is < CreateGigCommand.MinReward or > CreateGigCommand.MaxReward)
                return ServiceResult<int>.Fail("Reward must be between 1 and 10,000 credits.");
            if (command.Currency is { } c && !Enum.IsDefined(c))
                return ServiceResult<int>.Fail("Unknown currency.");

            // Step 1: insert the gig. SaveChanges inside the transaction gives us the new Id,
            //         but nothing is visible to other users until we commit.
            var gig = new Gig
            {
                Title = command.Title.Trim(),
                Description = command.Description.Trim(),
                Category = string.IsNullOrWhiteSpace(command.Category) ? null : command.Category.Trim(),
                Reward = command.Reward,
                Currency = command.Currency,
                RequesterId = requesterId,
                Status = GigStatus.Open,
                CreatedAt = DateTime.UtcNow
            };
            _db.Gigs.Add(gig);
            await _db.SaveChangesAsync(ct);

            // Step 2 (money gig): debit the wallet of the gig's currency. PaymentService ENLISTS in the
            //         transaction opened by RunInTransactionAsync, so if the debit fails, Step 1 is
            //         rolled back too, exactly as for credits below.
            if (gig.Currency is { } currency)
            {
                var hold = await _payments.HoldEscrowAsync(requesterId, gig.Id, currency, gig.Reward, ct);
                if (!hold.Succeeded) return ServiceResult<int>.Fail(hold.ErrorKey!, hold.ErrorArgs);

                _logger.LogInformation("Gig {GigId} created by {UserId}; {Reward} {Currency} held in escrow", gig.Id, requesterId, gig.Reward, currency);
                return ServiceResult<int>.Ok(gig.Id);
            }

            // Step 2 (credit gig): debit the requester. The balance check is part of the UPDATE's WHERE clause:
            //   UPDATE AspNetUsers SET CreditBalance = CreditBalance - @reward
            //   WHERE Id = @requester AND CreditBalance >= @reward
            // WHY not "load user, if (balance >= reward) balance -= reward, save"?
            //   Two simultaneous requests could both read 100, both pass the check and both spend:
            //   a classic race condition ("double spending"). One atomic statement prevents it.
            var debited = await _db.Users
                .Where(u => u.Id == requesterId && u.CreditBalance >= gig.Reward)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.CreditBalance, u => u.CreditBalance - gig.Reward), ct);

            if (debited == 0)
                // Returning a failure makes RunInTransactionAsync roll back Step 1 as well:
                // the gig row disappears, proving Atomicity.
                return ServiceResult<int>.Fail("You don't have enough credits to post a gig worth {0} credits.", gig.Reward);

            // Step 3: audit trail. Written in the same transaction, so ledger and balance never disagree.
            AddLedgerEntry(requesterId, gig.Id, -gig.Reward, TransactionType.EscrowHold, $"Escrow hold for gig #{gig.Id}");

            _logger.LogInformation("Gig {GigId} created by {UserId}; {Reward} credits held in escrow", gig.Id, requesterId, gig.Reward);
            return ServiceResult<int>.Ok(gig.Id);
        }, ct);

    // ======================================================================= 2. ACCEPT (Open -> In Progress)

    public Task<ServiceResult<int>> AcceptApplicationAsync(int applicationId, string requesterId, CancellationToken ct = default) =>
        RunInTransactionAsync(async () =>
        {
            var application = await _db.GigApplications
                .Include(a => a.Gig)
                .FirstOrDefaultAsync(a => a.Id == applicationId, ct);

            if (application is null) return ServiceResult<int>.Fail("Application not found.");
            var gig = application.Gig;
            if (gig.RequesterId != requesterId) return ServiceResult<int>.Fail("Only the gig owner can accept applications.");
            if (application.Status != ApplicationStatus.Pending) return ServiceResult<int>.Fail("This application is no longer pending.");

            // Guarded state transition (optimistic "compare-and-swap"): only succeeds if the gig is
            // STILL Open at the moment of the update. If two accepts race, exactly one wins.
            var now = DateTime.UtcNow;
            var moved = await _db.Gigs
                .Where(g => g.Id == gig.Id && g.Status == GigStatus.Open)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(g => g.Status, GigStatus.InProgress)
                    .SetProperty(g => g.ProviderId, application.ApplicantId)
                    .SetProperty(g => g.AcceptedAt, now), ct);

            if (moved == 0) return ServiceResult<int>.Fail("This gig is no longer open.");

            application.Status = ApplicationStatus.Accepted;
            await _db.GigApplications
                .Where(a => a.GigId == gig.Id && a.Id != application.Id && a.Status == ApplicationStatus.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, ApplicationStatus.Rejected), ct);

            _logger.LogInformation("Gig {GigId}: application {ApplicationId} accepted", gig.Id, application.Id);
            return ServiceResult<int>.Ok(gig.Id);
        }, ct);

    // ======================================================================= 3. COMPLETE + RELEASE ESCROW

    public Task<ServiceResult> CompleteGigAsync(int gigId, string requesterId, CancellationToken ct = default) =>
        RunInTransactionAsync(async () =>
        {
            var gig = await FindEscrowInfoAsync(gigId, ct);

            if (gig is null) return ServiceResult.Fail("Gig not found.");
            if (gig.RequesterId != requesterId) return ServiceResult.Fail("Only the gig owner can mark it as completed.");

            return await ReleaseToProviderAsync(gigId, gig, $"Payment for completing gig #{gigId}", ct);
        }, ct);

    // ======================================================================= 4. CANCEL + REFUND ESCROW

    public Task<ServiceResult> CancelGigAsync(int gigId, string requesterId, CancellationToken ct = default) =>
        RunInTransactionAsync(async () =>
        {
            var gig = await _db.Gigs.AsNoTracking()
                .Where(g => g.Id == gigId)
                .Select(g => new { g.RequesterId, g.Status, g.Reward, g.Currency })
                .FirstOrDefaultAsync(ct);

            if (gig is null) return ServiceResult.Fail("Gig not found.");
            if (gig.RequesterId != requesterId) return ServiceResult.Fail("Only the gig owner can cancel it.");

            // Business rule: once a provider is working, the requester cannot pull the money back
            // unilaterally (the provider can withdraw, or an admin can resolve a dispute).
            var moved = await _db.Gigs
                .Where(g => g.Id == gigId && g.Status == GigStatus.Open)
                .ExecuteUpdateAsync(s => s.SetProperty(g => g.Status, GigStatus.Cancelled), ct);

            if (moved == 0) return ServiceResult.Fail("Only open gigs can be cancelled.");

            await _db.GigApplications
                .Where(a => a.GigId == gigId && a.Status == ApplicationStatus.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, ApplicationStatus.Rejected), ct);

            await PayOutOfEscrowAsync(requesterId, gigId, gig.Reward, gig.Currency, isRelease: false,
                $"Refund for cancelled gig #{gigId}", ct);

            _logger.LogInformation("Gig {GigId} cancelled; {Reward} credits refunded", gigId, gig.Reward);
            return ServiceResult.Ok();
        }, ct);

    // ======================================================================= 5. WITHDRAW (In Progress -> Cancelled)

    public Task<ServiceResult> WithdrawAsync(int gigId, string providerId, CancellationToken ct = default) =>
        RunInTransactionAsync(async () =>
        {
            var gig = await FindEscrowInfoAsync(gigId, ct);

            if (gig is null) return ServiceResult.Fail("Gig not found.");
            // Only the provider may give the job up. WHY is that safe? The person calling this is the
            // one who would have received the credits, so nobody can use it to take money from someone else.
            if (gig.ProviderId != providerId) return ServiceResult.Fail("Only the assigned provider can withdraw from this gig.");

            return await RefundInProgressAsync(gigId, gig, $"Refund: provider withdrew from gig #{gigId}", ct);
        }, ct);

    // ======================================================================= 6. ADMIN DISPUTE RESOLUTION

    public Task<ServiceResult> ResolveDisputeAsync(int gigId, bool payProvider, string adminId, CancellationToken ct = default) =>
        RunInTransactionAsync(async () =>
        {
            // No ownership check here: the caller (AdminController) is restricted to the Admin role.
            var gig = await FindEscrowInfoAsync(gigId, ct);
            if (gig is null) return ServiceResult.Fail("Gig not found.");
            // Conflict of interest: an admin is also a student and may be one of the two parties.
            if (gig.RequesterId == adminId || gig.ProviderId == adminId)
                return ServiceResult.Fail("You can't resolve a gig you are part of. Ask another admin.");

            var result = payProvider
                // The admin's id goes into the ledger row itself: the audit trail must show WHO moved the money,
                // not only whose wallet changed (the log line below is not part of the database's history).
                ? await ReleaseToProviderAsync(gigId, gig, $"Admin {adminId} released payment for gig #{gigId}", ct)
                : await RefundInProgressAsync(gigId, gig, $"Admin {adminId} refunded gig #{gigId}", ct);

            if (result.Succeeded)
                _logger.LogWarning("Gig {GigId} resolved by admin {AdminId}: {Outcome}", gigId, adminId,
                    payProvider ? "paid provider" : "refunded requester");
            return result;
        }, ct);

    // ======================================================================= 7. ADMIN GRANT (the only source of credits)

    public const int MaxGrant = 10_000;
    /// <summary>Upper bound for one wallet, far below int.MaxValue so a balance can never overflow.</summary>
    public const int MaxBalance = 1_000_000_000;

    public Task<ServiceResult> GrantCreditsAsync(string email, int amount, string grantedBy, CancellationToken ct = default) =>
        RunInTransactionAsync(async () =>
        {
            if (amount is < 1 or > MaxGrant)
                return ServiceResult.Fail("Amount must be between 1 and 10,000 credits.");

            // Identity stores an upper-cased copy of the email for case-insensitive lookups.
            var normalized = (email ?? string.Empty).Trim().ToUpperInvariant();
            var userId = await _db.Users.Where(u => u.NormalizedEmail == normalized).Select(u => u.Id).FirstOrDefaultAsync(ct);
            if (userId is null)
                return ServiceResult.Fail("No user with the email '{0}' was found.", (email ?? string.Empty).Trim());

            // Balance update + ledger row in ONE transaction: a grant without a ledger entry would be
            // "money from nowhere" and would show up as a ledger mismatch on the admin dashboard.
            var rows = await _db.Users
                .Where(u => u.Id == userId && u.CreditBalance <= MaxBalance - amount)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.CreditBalance, u => u.CreditBalance + amount), ct);
            if (rows == 0)
                return ServiceResult.Fail("This user's balance is too high to receive more credits.");

            AddLedgerEntry(userId, null, amount, TransactionType.AdminGrant, $"Credits granted by {grantedBy}");

            _logger.LogWarning("{Amount} credits granted to user {UserId} by {GrantedBy}", amount, userId, grantedBy);
            return ServiceResult.Ok();
        }, ct);

    // ======================================================================= Shared escrow exits

    private sealed record EscrowInfo(string RequesterId, string? ProviderId, GigStatus Status, int Reward, CurrencyType? Currency);

    private Task<EscrowInfo?> FindEscrowInfoAsync(int gigId, CancellationToken ct) =>
        _db.Gigs.AsNoTracking()
            .Where(g => g.Id == gigId)
            .Select(g => new EscrowInfo(g.RequesterId, g.ProviderId, g.Status, g.Reward, g.Currency))
            .FirstOrDefaultAsync(ct);

    /// <summary>In Progress -> Completed, escrow paid to the provider. Must run inside a transaction.</summary>
    private async Task<ServiceResult> ReleaseToProviderAsync(int gigId, EscrowInfo gig, string description, CancellationToken ct)
    {
        if (gig.Status != GigStatus.InProgress || gig.ProviderId is null)
            return ServiceResult.Fail("Only gigs that are in progress can be completed.");

        // Step 1: In Progress -> Completed. The status guard makes payout idempotent:
        // a double-click or replayed request finds Status = Completed and changes 0 rows.
        // It is also what makes "complete" and "withdraw/refund" mutually exclusive: both start
        // from In Progress, so when they race exactly one UPDATE matches the row.
        var now = DateTime.UtcNow;
        var moved = await _db.Gigs
            .Where(g => g.Id == gigId && g.Status == GigStatus.InProgress)
            .ExecuteUpdateAsync(s => s
                .SetProperty(g => g.Status, GigStatus.Completed)
                .SetProperty(g => g.CompletedAt, now), ct);

        if (moved == 0) return ServiceResult.Fail("This gig is no longer in progress.");

        // Step 2: pay the provider out of escrow (same transaction as Step 1).
        await PayOutOfEscrowAsync(gig.ProviderId, gigId, gig.Reward, gig.Currency, isRelease: true, description, ct);

        _logger.LogInformation("Gig {GigId} completed; {Reward} credits released to {ProviderId}", gigId, gig.Reward, gig.ProviderId);
        return ServiceResult.Ok();
    }

    /// <summary>In Progress -> Cancelled, escrow returned to the requester. Must run inside a transaction.</summary>
    private async Task<ServiceResult> RefundInProgressAsync(int gigId, EscrowInfo gig, string description, CancellationToken ct)
    {
        var moved = await _db.Gigs
            .Where(g => g.Id == gigId && g.Status == GigStatus.InProgress)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.Status, GigStatus.Cancelled), ct);

        if (moved == 0) return ServiceResult.Fail("This gig is no longer in progress.");

        await PayOutOfEscrowAsync(gig.RequesterId, gigId, gig.Reward, gig.Currency, isRelease: false, description, ct);

        _logger.LogInformation("Gig {GigId} cancelled while in progress; {Reward} credits refunded to {RequesterId}", gigId, gig.Reward, gig.RequesterId);
        return ServiceResult.Ok();
    }

    // ======================================================================= Transaction infrastructure

    /// <summary>
    /// Unit-of-Work wrapper around an explicit <see cref="IDbContextTransaction"/>.
    ///
    /// WHY an explicit transaction when SaveChanges() is already transactional?
    ///   SaveChanges() only covers the changes it flushes in that one call. Our operations mix
    ///   SaveChanges with ExecuteUpdateAsync (which runs immediately) and sometimes several
    ///   SaveChanges calls. Only an explicit transaction groups ALL of them into one atomic unit.
    ///
    /// WHY the execution strategy?
    ///   If connection resiliency (automatic retries) is enabled, e.g. on SQL Server or Azure,
    ///   EF Core requires the whole transaction to be retried as a block, never half of it.
    /// </summary>
    private async Task<TResult> RunInTransactionAsync<TResult>(Func<Task<TResult>> work, CancellationToken ct)
        where TResult : ServiceResult
    {
        var strategy = _db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction = await _db.Database.BeginTransactionAsync(ct);
            try
            {
                var result = await work();

                if (!result.Succeeded)
                {
                    // Business rule violated -> undo everything (ROLLBACK).
                    await transaction.RollbackAsync(ct);
                    _db.ChangeTracker.Clear();
                    return result;
                }

                await _db.SaveChangesAsync(ct);      // flush tracked changes (ledger rows, application status)
                await transaction.CommitAsync(ct);   // COMMIT: all changes become visible together
                return result;
            }
            catch
            {
                // Unexpected error -> disposing the uncommitted transaction performs the ROLLBACK.
                _db.ChangeTracker.Clear();
                throw;
            }
        });
    }

    /// <summary>
    /// Pays a gig's escrow out to <paramref name="userId"/> in the gig's own currency: credits stay in this
    /// class; money goes through PaymentService, which enlists in the current transaction. The caller has
    /// already won the guarded status update, so this runs at most once per gig.
    /// </summary>
    private async Task PayOutOfEscrowAsync(string userId, int gigId, int amount, CurrencyType? currency, bool isRelease,
        string description, CancellationToken ct)
    {
        if (currency is null)
        {
            await CreditUserAsync(userId, gigId, amount, isRelease ? TransactionType.EscrowRelease : TransactionType.EscrowRefund, description, ct);
            return;
        }

        // PaymentService throws (never returns a failure) if the money cannot be paid, which rolls back
        // the gig's status change as well.
        if (isRelease) await _payments.ReleaseEscrowAsync(userId, gigId, currency.Value, amount, description, ct);
        else await _payments.RefundEscrowAsync(userId, gigId, currency.Value, amount, description, ct);
    }

    private async Task CreditUserAsync(string userId, int gigId, int amount, TransactionType type, string description, CancellationToken ct)
    {
        var rows = await _db.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.CreditBalance, u => u.CreditBalance + amount), ct);

        // Escrowed credits with no recipient would be "lost money": treat it as a fatal error so
        // the surrounding transaction rolls back and the gig status change is undone as well.
        if (rows == 0)
            throw new InvalidOperationException($"Cannot credit escrow for gig {gigId}: user {userId} not found.");

        AddLedgerEntry(userId, gigId, amount, type, description);
    }

    /// <summary>Append-only ledger (double-entry style audit trail): balances can be re-derived from it.</summary>
    private void AddLedgerEntry(string userId, int? gigId, int amount, TransactionType type, string description) =>
        _db.CreditTransactions.Add(new CreditTransaction
        {
            UserId = userId,
            GigId = gigId,
            Amount = amount,
            Type = type,
            Description = description,
            CreatedAt = DateTime.UtcNow
        });
}
