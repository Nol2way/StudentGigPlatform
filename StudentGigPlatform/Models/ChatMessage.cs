using System.ComponentModel.DataAnnotations;

namespace StudentGigPlatform.Models;

/// <summary>A chat message between the requester and provider of a gig. Persisted so history survives reloads.</summary>
public class ChatMessage
{
    public const int MaxLength = 2000;

    public long Id { get; set; }

    public int GigId { get; set; }
    public Gig Gig { get; set; } = null!;

    [Required]
    public string SenderId { get; set; } = string.Empty;
    public User Sender { get; set; } = null!;

    [Required, MaxLength(MaxLength)]
    public string Content { get; set; } = string.Empty;

    public DateTime SentAt { get; set; } = DateTime.UtcNow;
}
