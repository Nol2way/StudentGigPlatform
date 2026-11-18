using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace StudentGigPlatform.Models;

/// <summary>
/// Platform user. Extends ASP.NET Core Identity's user so authentication (login, password
/// hashing, cookies) comes for free, and adds the virtual-credit wallet.
///
/// New accounts start with 0 credits. Credits enter the system only when an administrator grants
/// them (logged as AdminGrant in the ledger), so creating many accounts creates no money.
/// </summary>
public class User : IdentityUser
{
    [MaxLength(100)]
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Spendable credits. Never modified directly by controllers; only GigTransactionService changes it,
    /// using atomic SQL updates. A DB check constraint (see ApplicationDbContext) forbids negatives,
    /// and EF is configured to never write this column when a User entity is saved.
    /// </summary>
    public int CreditBalance { get; set; }

    // ------------------------------------------------------------------ Dual money wallet
    // Two physically separate columns, one per CurrencyType. WHY not one "Balance" + a currency column?
    // A user holds BOTH currencies at once, and a debit must never be able to draw test money to pay
    // a real-money gig. With separate columns every UPDATE names exactly one wallet, so mixing them up
    // would need an explicit, reviewable line of code rather than a wrong filter value.
    //
    // Same protection rules as CreditBalance: changed ONLY by PaymentService via atomic SQL, never by
    // saving a User entity (see ApplicationDbContext), and DB check constraints forbid negatives.

    /// <summary>Simulated money (CurrencyType.TestMoney). The user can top it up instantly for testing.</summary>
    public decimal TestBalance { get; set; }

    // Navigation properties
    public ICollection<Gig> PostedGigs { get; set; } = new List<Gig>();
    public ICollection<Gig> ProvidedGigs { get; set; } = new List<Gig>();
    public ICollection<GigApplication> Applications { get; set; } = new List<GigApplication>();
    public ICollection<CreditTransaction> Transactions { get; set; } = new List<CreditTransaction>();
    public ICollection<TransactionHistory> WalletTransactions { get; set; } = new List<TransactionHistory>();

    /// <summary>Name shown in the UI; falls back to the login name when no display name is set.</summary>
    public string NameForDisplay => string.IsNullOrWhiteSpace(DisplayName) ? UserName ?? "Unknown" : DisplayName;
}
