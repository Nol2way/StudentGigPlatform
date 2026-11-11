using Microsoft.EntityFrameworkCore;
using StudentGigPlatform.Models;
using StudentGigPlatform.ViewModels;

namespace StudentGigPlatform.Services;

/// <inheritdoc cref="IAdminService"/>
public class AdminService : IAdminService
{
    private readonly ApplicationDbContext _db;

    public AdminService(ApplicationDbContext db) => _db = db;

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
            .Select(g => new { Status = g.Key, Count = g.Count(), Reward = g.Sum(x => x.Reward) })
            .ToListAsync(ct);

        int CountOf(GigStatus s) => gigsByStatus.FirstOrDefault(x => x.Status == s)?.Count ?? 0;
        int RewardOf(GigStatus s) => gigsByStatus.FirstOrDefault(x => x.Status == s)?.Reward ?? 0;

        var creditsInWallets = await _db.Users.SumAsync(u => u.CreditBalance, ct);

        // Integrity audit: each user's balance must equal starter credits + the sum of their ledger rows.
        // A non-zero result means a balance was changed without a matching ledger entry.
        var ledgerMismatches = await _db.Users
            .CountAsync(u => u.CreditBalance != User.StarterCredits +
                             (_db.CreditTransactions.Where(t => t.UserId == u.Id).Sum(t => (int?)t.Amount) ?? 0), ct);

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

        var topEarners = await _db.Gigs.AsNoTracking()
            .Where(g => g.Status == GigStatus.Completed && g.ProviderId != null)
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
            CreditsIssued = totalUsers * User.StarterCredits,
            LedgerMismatches = ledgerMismatches,
            RecentGigs = recentGigs,
            TopEarners = topEarners
        };
    }
}
