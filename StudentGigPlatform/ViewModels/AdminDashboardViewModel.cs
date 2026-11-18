using System.ComponentModel.DataAnnotations;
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

    /// <summary>Credits that should exist: the sum of all admin grants (accounts start at 0, nothing else mints money).</summary>
    public int CreditsIssued { get; init; }

    /// <summary>
    /// Conservation-of-money check: wallets + escrow must equal everything ever issued.
    /// If this is ever false, credits were created or destroyed outside the escrow engine.
    /// </summary>
    public bool IsMoneySupplyConsistent => CreditsInWallets + CreditsInEscrow == CreditsIssued;

    /// <summary>Users whose balance differs from the sum of their ledger rows. Should be 0.</summary>
    public int LedgerMismatches { get; init; }

    /// <summary>The same two checks for each money currency (currently only Test Money), one row each.</summary>
    public IReadOnlyList<MoneyAuditRow> MoneyAudit { get; init; } = Array.Empty<MoneyAuditRow>();

    /// <summary>True only if credits AND every money currency pass both checks.</summary>
    public bool IsHealthy => IsMoneySupplyConsistent && LedgerMismatches == 0 && MoneyAudit.All(m => m.IsHealthy);

    /// <summary>Gigs whose credits are still locked in escrow with a provider assigned, oldest first.
    /// These are the ones an admin may have to resolve if the two students stop cooperating.</summary>
    public IReadOnlyList<AdminInProgressGigViewModel> InProgressGigList { get; init; } = Array.Empty<AdminInProgressGigViewModel>();

    public IReadOnlyList<AdminRecentGigViewModel> RecentGigs { get; init; } = Array.Empty<AdminRecentGigViewModel>();
    public IReadOnlyList<AdminTopEarnerViewModel> TopEarners { get; init; } = Array.Empty<AdminTopEarnerViewModel>();
}

/// <summary>
/// Integrity check of one money currency:
///   1. conservation: wallets + escrow == money that entered the system (TopUp rows of that currency)
///   2. per-user:     each user's balance == SUM of that user's ledger rows of that currency
/// Either check failing means money was created, destroyed or moved without a ledger row.
/// </summary>
public class MoneyAuditRow
{
    public CurrencyType Currency { get; init; }
    public decimal InWallets { get; init; }
    public decimal InEscrow { get; init; }
    public decimal ToppedUp { get; init; }
    public int LedgerMismatches { get; init; }

    public bool IsConserved => InWallets + InEscrow == ToppedUp;
    public bool IsHealthy => IsConserved && LedgerMismatches == 0;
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

/// <summary>Form model for the "Grant credits" box on the admin dashboard.</summary>
public class GrantCreditsViewModel
{
    [Required(ErrorMessage = "The {0} field is required.")]
    [EmailAddress(ErrorMessage = "The {0} field is not a valid e-mail address.")]
    [Display(Name = "Email")]
    public string Email { get; set; } = string.Empty;

    [Range(1, 10_000, ErrorMessage = "Amount must be between 1 and 10,000 credits.")]
    [Display(Name = "Amount")]
    public int Amount { get; set; } = 100;
}

public class AdminInProgressGigViewModel
{
    public int Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string RequesterName { get; init; } = string.Empty;
    public string ProviderName { get; init; } = string.Empty;
    public int Reward { get; init; }
    public DateTime? AcceptedAt { get; init; }
}

public class AdminTopEarnerViewModel
{
    public string Name { get; init; } = string.Empty;
    public int CompletedGigs { get; init; }
    public int CreditsEarned { get; init; }
}
