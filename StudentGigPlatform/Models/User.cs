using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace StudentGigPlatform.Models;

/// <summary>
/// Platform user. Extends ASP.NET Core Identity's user so authentication (login, password
/// hashing, cookies) comes for free, and adds the virtual-credit wallet.
/// </summary>
public class User : IdentityUser
{
    /// <summary>Starting balance every new account receives.</summary>
    public const int StarterCredits = 100;

    [MaxLength(100)]
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Spendable credits. Never modified directly by controllers; only PaymentService changes it,
    /// using atomic SQL updates. A DB check constraint (see ApplicationDbContext) forbids negatives.
    /// </summary>
    public int CreditBalance { get; set; } = StarterCredits;

    // Navigation properties
    public ICollection<Gig> PostedGigs { get; set; } = new List<Gig>();
    public ICollection<Gig> ProvidedGigs { get; set; } = new List<Gig>();
    public ICollection<GigApplication> Applications { get; set; } = new List<GigApplication>();
    public ICollection<CreditTransaction> Transactions { get; set; } = new List<CreditTransaction>();

    /// <summary>Name shown in the UI; falls back to the login name when no display name is set.</summary>
    public string NameForDisplay => string.IsNullOrWhiteSpace(DisplayName) ? UserName ?? "Unknown" : DisplayName;
}
