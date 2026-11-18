using System.ComponentModel.DataAnnotations;

namespace StudentGigPlatform.Models;

/// <summary>
/// Lifecycle of a gig:
///   Open        -> credits are held in escrow, students can apply
///   InProgress  -> requester accepted one applicant (the provider); chat is unlocked
///   Completed   -> requester confirmed the work; escrow released to the provider
///   Cancelled   -> escrow refunded to the requester: the requester cancelled while still Open,
///                  the provider withdrew while InProgress, or an admin resolved a dispute
/// </summary>
public enum GigStatus
{
    Open = 0,
    InProgress = 1,
    Completed = 2,
    Cancelled = 3
}

/// <summary>A job request ("REQ") posted by a student who needs help.</summary>
public class Gig
{
    public int Id { get; set; }

    [Required, MaxLength(120)]
    public string Title { get; set; } = string.Empty;

    [Required, MaxLength(4000)]
    public string Description { get; set; } = string.Empty;

    [MaxLength(60)]
    public string? Category { get; set; }

    /// <summary>
    /// Amount paid to the provider on completion (held in escrow until then), in the unit given by
    /// <see cref="Currency"/>: credits, or whole Baht of test/real money.
    /// </summary>
    public int Reward { get; set; }

    /// <summary>
    /// How the reward is paid. <c>null</c> = platform credits (the original system, so every gig created
    /// before the wallet existed keeps working unchanged). TestMoney = escrow is taken from,
    /// and paid back to, the matching money wallet. Fixed when the gig is posted; never changes afterwards,
    /// so hold, release and refund always touch the same wallet.
    /// </summary>
    public CurrencyType? Currency { get; set; }

    public GigStatus Status { get; set; } = GigStatus.Open;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? AcceptedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    /// <summary>The student who posted (and pays for) the gig.</summary>
    [Required]
    public string RequesterId { get; set; } = string.Empty;
    public User Requester { get; set; } = null!;

    /// <summary>The student doing the work. Null until an application is accepted.</summary>
    public string? ProviderId { get; set; }
    public User? Provider { get; set; }

    public ICollection<GigApplication> Applications { get; set; } = new List<GigApplication>();
    public ICollection<ChatMessage> Messages { get; set; } = new List<ChatMessage>();
    public ICollection<GigAttachment> Attachments { get; set; } = new List<GigAttachment>();
    public ICollection<GigBookmark> Bookmarks { get; set; } = new List<GigBookmark>();
}
