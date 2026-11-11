using StudentGigPlatform.Models;

namespace StudentGigPlatform.ViewModels;

/// <summary>Model for Views/Admin/Index.cshtml. Pure numbers and display rows, no entities.</summary>
public class AdminDashboardViewModel
{
    // --- Users
    public int TotalUsers { get; init; }
    public int TotalAdmins { get; init; }

    // --- Gigs by status
    public int OpenGigs { get; init; }
    public int InProgressGigs { get; init; }
    public int CompletedGigs { get; init; }
    public int CancelledGigs { get; init; }
    public int TotalGigs => OpenGigs + InProgressGigs + CompletedGigs + CancelledGigs;
    public int TotalApplications { get; init; }
    public int TotalMessages { get; init; }

    // --- Credit economy
    public int CreditsInWallets { get; init; }
    public int CreditsInEscrow { get; init; }
    public int CreditsPaidOut { get; init; }

    /// <summary>Credits that should exist: every user starts with StarterCredits and nothing else mints money.</summary>
    public int CreditsIssued { get; init; }

    /// <summary>
    /// Conservation-of-money check: wallets + escrow must equal everything ever issued.
    /// If this is ever false, credits were created or destroyed outside the escrow engine.
    /// </summary>
    public bool IsMoneySupplyConsistent => CreditsInWallets + CreditsInEscrow == CreditsIssued;

    /// <summary>Users whose balance differs from StarterCredits + sum(ledger). Should be 0.</summary>
    public int LedgerMismatches { get; init; }

    public IReadOnlyList<AdminRecentGigViewModel> RecentGigs { get; init; } = Array.Empty<AdminRecentGigViewModel>();
    public IReadOnlyList<AdminTopEarnerViewModel> TopEarners { get; init; } = Array.Empty<AdminTopEarnerViewModel>();
}

public class AdminRecentGigViewModel
{
    public int Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string RequesterName { get; init; } = string.Empty;
    public int Reward { get; init; }
    public GigStatus Status { get; init; }
    public DateTime CreatedAt { get; init; }
}

public class AdminTopEarnerViewModel
{
    public string Name { get; init; } = string.Empty;
    public int CompletedGigs { get; init; }
    public int CreditsEarned { get; init; }
}
