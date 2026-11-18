namespace StudentGigPlatform.Models;

/// <summary>
/// "Save for later": a student bookmarks a gig to find it again under Gigs → Saved.
/// The composite primary key (UserId, GigId) makes a duplicate bookmark impossible at the database level.
/// </summary>
public class GigBookmark
{
    public string UserId { get; set; } = string.Empty;
    public User User { get; set; } = null!;

    public int GigId { get; set; }
    public Gig Gig { get; set; } = null!;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
