using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Localization;
using StudentGigPlatform.Models;
using StudentGigPlatform.ViewModels;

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
/// </summary>
public class GigTransactionService : IGigTransactionService
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<GigTransactionService> _logger;
    private readonly IStringLocalizer<SharedResource> _L;

    public GigTransactionService(ApplicationDbContext db, ILogger<GigTransactionService> logger, IStringLocalizer<SharedResource> localizer)
    {
        _db = db;
        _logger = logger;
        _L = localizer;
    }

    public async Task<int> GetBalanceAsync(string userId, CancellationToken ct = default) =>
        await _db.Users.Where(u => u.Id == userId).Select(u => u.CreditBalance).FirstOrDefaultAsync(ct);

    // ======================================================================= 1. CREATE + HOLD ESCROW

    public Task<ServiceResult<int>> CreateGigWithEscrowAsync(CreateGigViewModel model, string requesterId, CancellationToken ct = default) =>
        RunInTransactionAsync(async () =>
        {
            // Step 1: insert the gig. SaveChanges inside the transaction gives us the new Id,
            //         but nothing is visible to other users until we commit.
            var gig = new Gig
            {
                Title = model.Title.Trim(),
                Description = model.Description.Trim(),
                Category = string.IsNullOrWhiteSpace(model.Category) ? null : model.Category.Trim(),
                Reward = model.Reward,
                RequesterId = requesterId,
                Status = GigStatus.Open,
                CreatedAt = DateTime.UtcNow
            };
            _db.Gigs.Add(gig);
            await _db.SaveChangesAsync(ct);

            // Step 2: debit the requester. The balance check is part of the UPDATE's WHERE clause:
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
                return ServiceResult<int>.Fail(_L["You don't have enough credits to post a gig worth {0} credits.", gig.Reward]);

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

            if (application is null) return ServiceResult<int>.Fail(_L["Application not found."]);
            var gig = application.Gig;
            if (gig.RequesterId != requesterId) return ServiceResult<int>.Fail(_L["Only the gig owner can accept applications."]);
            if (application.Status != ApplicationStatus.Pending) return ServiceResult<int>.Fail(_L["This application is no longer pending."]);

            // Guarded state transition (optimistic "compare-and-swap"): only succeeds if the gig is
            // STILL Open at the moment of the update. If two accepts race, exactly one wins.
            var now = DateTime.UtcNow;
            var moved = await _db.Gigs
                .Where(g => g.Id == gig.Id && g.Status == GigStatus.Open)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(g => g.Status, GigStatus.InProgress)
                    .SetProperty(g => g.ProviderId, application.ApplicantId)
                    .SetProperty(g => g.AcceptedAt, now), ct);

            if (moved == 0) return ServiceResult<int>.Fail(_L["This gig is no longer open."]);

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
            var gig = await _db.Gigs.AsNoTracking()
                .Where(g => g.Id == gigId)
                .Select(g => new { g.RequesterId, g.ProviderId, g.Status, g.Reward })
                .FirstOrDefaultAsync(ct);

            if (gig is null) return ServiceResult.Fail(_L["Gig not found."]);
            if (gig.RequesterId != requesterId) return ServiceResult.Fail(_L["Only the gig owner can mark it as completed."]);
            if (gig.Status != GigStatus.InProgress || gig.ProviderId is null)
                return ServiceResult.Fail(_L["Only gigs that are in progress can be completed."]);

            // Step 1: In Progress -> Completed. The status guard makes payout idempotent:
            // a double-click or replayed request finds Status = Completed and changes 0 rows.
            var now = DateTime.UtcNow;
            var moved = await _db.Gigs
                .Where(g => g.Id == gigId && g.Status == GigStatus.InProgress)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(g => g.Status, GigStatus.Completed)
                    .SetProperty(g => g.CompletedAt, now), ct);

            if (moved == 0) return ServiceResult.Fail(_L["This gig has already been completed."]);

            // Step 2: pay the provider out of escrow (same transaction as Step 1).
            await CreditUserAsync(gig.ProviderId, gigId, gig.Reward, TransactionType.EscrowRelease,
                $"Payment for completing gig #{gigId}", ct);

            _logger.LogInformation("Gig {GigId} completed; {Reward} credits released to {ProviderId}", gigId, gig.Reward, gig.ProviderId);
            return ServiceResult.Ok();
        }, ct);

    // ======================================================================= 4. CANCEL + REFUND ESCROW

    public Task<ServiceResult> CancelGigAsync(int gigId, string requesterId, CancellationToken ct = default) =>
        RunInTransactionAsync(async () =>
        {
            var gig = await _db.Gigs.AsNoTracking()
                .Where(g => g.Id == gigId)
                .Select(g => new { g.RequesterId, g.Status, g.Reward })
                .FirstOrDefaultAsync(ct);

            if (gig is null) return ServiceResult.Fail(_L["Gig not found."]);
            if (gig.RequesterId != requesterId) return ServiceResult.Fail(_L["Only the gig owner can cancel it."]);

            // Business rule: once a provider is working, the requester cannot pull the money back.
            var moved = await _db.Gigs
                .Where(g => g.Id == gigId && g.Status == GigStatus.Open)
                .ExecuteUpdateAsync(s => s.SetProperty(g => g.Status, GigStatus.Cancelled), ct);

            if (moved == 0) return ServiceResult.Fail(_L["Only open gigs can be cancelled."]);

            await _db.GigApplications
                .Where(a => a.GigId == gigId && a.Status == ApplicationStatus.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, ApplicationStatus.Rejected), ct);

            await CreditUserAsync(requesterId, gigId, gig.Reward, TransactionType.EscrowRefund,
                $"Refund for cancelled gig #{gigId}", ct);

            _logger.LogInformation("Gig {GigId} cancelled; {Reward} credits refunded", gigId, gig.Reward);
            return ServiceResult.Ok();
        }, ct);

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
    private void AddLedgerEntry(string userId, int gigId, int amount, TransactionType type, string description) =>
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
