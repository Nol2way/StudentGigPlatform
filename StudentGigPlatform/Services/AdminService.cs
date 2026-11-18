using Microsoft.EntityFrameworkCore;
using StudentGigPlatform.Models;
using StudentGigPlatform.ViewModels;

namespace StudentGigPlatform.Services;

/// <inheritdoc cref="IAdminService"/>
public class AdminService : IAdminService
{
    private const int InProgressListSize = 20;

    private readonly ApplicationDbContext _db;

    public AdminService(ApplicationDbContext db) => _db = db;

    /// <summary>
    /// Re-derives every money balance from the ledger and compares (see <see cref="MoneyAuditRow"/>).
    ///
    /// The sums are done in C# with exact decimal arithmetic. Only a few small columns are streamed per
    /// row, which is fine at this project's scale; MySQL could also SUM the DECIMAL columns in SQL.
    /// </summary>
    private async Task<IReadOnlyList<MoneyAuditRow>> AuditMoneyAsync(CancellationToken ct)
    {
        var balances = await _db.Users.AsNoTracking()
            .Select(u => new { u.Id, u.TestBalance })
            .ToListAsync(ct);

        var ledger = new Dictionary<(string UserId, CurrencyType Currency), decimal>();
        var toppedUp = new Dictionary<CurrencyType, decimal>();
        await foreach (var row in _db.TransactionHistories.AsNoTracking()
                           .Select(t => new { t.UserId, t.Currency, t.Type, t.Amount })
                           .AsAsyncEnumerable().WithCancellation(ct))
        {
            ledger[(row.UserId, row.Currency)] = ledger.GetValueOrDefault((row.UserId, row.Currency)) + row.Amount;
            if (row.Type == WalletTransactionType.TopUp)
                toppedUp[row.Currency] = toppedUp.GetValueOrDefault(row.Currency) + row.Amount;
        }

        // Escrow is not a table: it is the reward of every money gig that is still Open or In Progress.
        var escrow = await _db.Gigs.AsNoTracking()
            .Where(g => g.Currency != null && (g.Status == GigStatus.Open || g.Status == GigStatus.InProgress))
            .GroupBy(g => g.Currency!.Value)
            .Select(g => new { Currency = g.Key, Total = g.Sum(x => x.Reward) })
            .ToDictionaryAsync(x => x.Currency, x => (decimal)x.Total, ct);

        return Enum.GetValues<CurrencyType>().Select(currency =>
        {
            decimal BalanceOf(decimal test) => currency switch
            {
                CurrencyType.TestMoney => test,
                _ => throw new InvalidOperationException($"No wallet column for currency {currency}.")
            };
            return new MoneyAuditRow
            {
                Currency = currency,
                InWallets = balances.Sum(u => BalanceOf(u.TestBalance)),
                InEscrow = escrow.GetValueOrDefault(currency),
                ToppedUp = toppedUp.GetValueOrDefault(currency),
                LedgerMismatches = balances.Count(u =>
                    BalanceOf(u.TestBalance) != ledger.GetValueOrDefault((u.Id, currency)))
            };
        }).ToList();
    }

    public async Task<AdminDashboardViewModel> GetDashboardAsync(CancellationToken ct = default)
    {
        // WHY aggregate in SQL (GroupBy/Sum/Count) instead of loading rows into memory?
        // The database returns a handful of numbers rather than every row, so the page stays fast
        // however large the tables grow.
        var totalUsers = await _db.Users.CountAsync(ct);

        var adminRoleId = await _db.Roles.Where(r => r.Name == AppRoles.Admin).Select(r => r.Id).FirstOrDefaultAsync(ct);
        var totalAdmins = adminRoleId is null ? 0 : await _db.UserRoles.CountAsync(ur => ur.RoleId == adminRoleId, ct);

        var gigsByStatus = await _db.Gigs
            .GroupBy(g => g.Status)
            // Counts include every gig, but only CREDIT gigs (Currency == null) add to the credit totals:
            // money gigs' escrow lives in the money wallets and has its own ledger (TransactionHistories).
            .Select(g => new { Status = g.Key, Count = g.Count(), Reward = g.Sum(x => x.Currency == null ? x.Reward : 0) })
            .ToListAsync(ct);

        int CountOf(GigStatus s) => gigsByStatus.FirstOrDefault(x => x.Status == s)?.Count ?? 0;
        int RewardOf(GigStatus s) => gigsByStatus.FirstOrDefault(x => x.Status == s)?.Reward ?? 0;

        var creditsInWallets = await _db.Users.SumAsync(u => u.CreditBalance, ct);

        // Integrity audit: accounts start at 0, so each balance must equal the sum of that user's ledger rows.
        // A non-zero result means a balance was changed without a matching ledger entry.
        var ledgerMismatches = await _db.Users
            .CountAsync(u => u.CreditBalance !=
                             (_db.CreditTransactions.Where(t => t.UserId == u.Id).Sum(t => (int?)t.Amount) ?? 0), ct);

        // Credits only come into existence through admin grants, so that is the whole money supply.
        var creditsIssued = await _db.CreditTransactions
            .Where(t => t.Type == TransactionType.AdminGrant)
            .SumAsync(t => (int?)t.Amount, ct) ?? 0;

        var moneyAudit = await AuditMoneyAsync(ct);

        var recentGigs = await _db.Gigs.AsNoTracking()
            .OrderByDescending(g => g.CreatedAt)
            .Take(8)
            .Select(g => new AdminRecentGigViewModel
            {
                Id = g.Id,
                Title = g.Title,
                RequesterName = g.Requester.DisplayName != "" ? g.Requester.DisplayName : g.Requester.UserName!,
                Reward = g.Reward,
                Status = g.Status,
                CreatedAt = g.CreatedAt
            })
            .ToListAsync(ct);

        var inProgress = await _db.Gigs.AsNoTracking()
            .Where(g => g.Status == GigStatus.InProgress && g.ProviderId != null)
            .OrderBy(g => g.AcceptedAt)
            .Take(InProgressListSize)
            .Select(g => new AdminInProgressGigViewModel
            {
                Id = g.Id,
                Title = g.Title,
                RequesterName = g.Requester.DisplayName != "" ? g.Requester.DisplayName : g.Requester.UserName!,
                ProviderName = g.Provider!.DisplayName != "" ? g.Provider.DisplayName : g.Provider.UserName!,
                Reward = g.Reward,
                AcceptedAt = g.AcceptedAt
            })
            .ToListAsync(ct);

        var topEarners = await _db.Gigs.AsNoTracking()
            .Where(g => g.Status == GigStatus.Completed && g.ProviderId != null && g.Currency == null)
            .GroupBy(g => new { g.ProviderId, g.Provider!.DisplayName, g.Provider.UserName })
            .Select(g => new AdminTopEarnerViewModel
            {
                Name = g.Key.DisplayName != "" ? g.Key.DisplayName : g.Key.UserName!,
                CompletedGigs = g.Count(),
                CreditsEarned = g.Sum(x => x.Reward)
            })
            .OrderByDescending(x => x.CreditsEarned)
            .Take(5)
            .ToListAsync(ct);

        return new AdminDashboardViewModel
        {
            TotalUsers = totalUsers,
            TotalAdmins = totalAdmins,
            OpenGigs = CountOf(GigStatus.Open),
            InProgressGigs = CountOf(GigStatus.InProgress),
            CompletedGigs = CountOf(GigStatus.Completed),
            CancelledGigs = CountOf(GigStatus.Cancelled),
            TotalApplications = await _db.GigApplications.CountAsync(ct),
            TotalMessages = await _db.ChatMessages.CountAsync(ct),
            CreditsInWallets = creditsInWallets,
            // Escrow is not a table: it's the rewards of gigs that are still Open or In Progress.
            CreditsInEscrow = RewardOf(GigStatus.Open) + RewardOf(GigStatus.InProgress),
            CreditsPaidOut = RewardOf(GigStatus.Completed),
            CreditsIssued = creditsIssued,
            LedgerMismatches = ledgerMismatches,
            MoneyAudit = moneyAudit,
            InProgressGigList = inProgress,
            RecentGigs = recentGigs,
            TopEarners = topEarners
        };
    }
}
 