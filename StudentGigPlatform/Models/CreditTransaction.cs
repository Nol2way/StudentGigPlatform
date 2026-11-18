using System.ComponentModel.DataAnnotations;

namespace StudentGigPlatform.Models;

public enum TransactionType
{
    /// <summary>Credits moved from the requester's wallet into escrow when a gig is posted.</summary>
    EscrowHold = 0,
    /// <summary>Escrowed credits paid out to the provider when the gig is completed.</summary>
    EscrowRelease = 1,
    /// <summary>Escrowed credits returned to the requester when an open gig is cancelled.</summary>
    EscrowRefund = 2,
    /// <summary>New credits issued to a user by an administrator. The ONLY way credits are created.</summary>
    AdminGrant = 3
}

/// <summary>
/// Append-only credit ledger ("Transaction" table). Every balance change writes one row so the
/// history is auditable. Named CreditTransaction to avoid clashing with System.Transactions.Transaction
/// and EF Core's own database-transaction types.
/// </summary>
public class CreditTransaction
{
    public int Id { get; set; }

    [Required]
    public string UserId { get; set; } = string.Empty;
    public User User { get; set; } = null!;

    public int? GigId { get; set; }
    public Gig? Gig { get; set; }

    /// <summary>Signed change to the user's balance: negative = debit, positive = credit.</summary>
    public int Amount { get; set; }

    public TransactionType Type { get; set; }

    [MaxLength(200)]
    public string? Description { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
