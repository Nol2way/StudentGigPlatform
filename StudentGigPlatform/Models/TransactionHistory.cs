using System.ComponentModel.DataAnnotations;

namespace StudentGigPlatform.Models;

/// <summary>
/// Append-only ledger of the Test Money wallet (User.TestBalance). The credit wallet keeps its
/// own ledger (<see cref="CreditTransaction"/>); the two are separate because they measure different
/// things (credits are whole points, money has decimals).
///
/// INVARIANT (checked by the integration tests):
///   for each user and each currency c:  balance(c) == SUM(Amount of this user's rows WHERE Currency = c)
/// Every balance change is written in the SAME database transaction as its ledger row, so the
/// ledger is a complete, auditable history from which every balance can be re-derived.
/// </summary>
public class TransactionHistory
{
    public int Id { get; set; }

    [Required]
    public string UserId { get; set; } = string.Empty;
    public User User { get; set; } = null!;

    /// <summary>The gig this movement belongs to; null for top-ups.</summary>
    public int? GigId { get; set; }
    public Gig? Gig { get; set; }

    /// <summary>
    /// Which wallet column this row affected. This is what makes test and real money
    /// distinguishable in reports, statements and audits.
    /// </summary>
    public CurrencyType Currency { get; set; }

    public WalletTransactionType Type { get; set; }

    /// <summary>Signed change to the wallet: negative = debit, positive = credit. Two decimal places.</summary>
    public decimal Amount { get; set; }

    [MaxLength(200)]
    public string? Description { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
