using System.ComponentModel.DataAnnotations;

namespace StudentGigPlatform.Models;

/// <summary>
/// A file or image attached to a gig (a brief, a sketch, a finished deliverable...).
///
/// The bytes live on disk (see AttachmentService), NOT in the database: only metadata is stored here.
/// <see cref="StoredFileName"/> is a random GUID chosen by the server, never the name the user sent,
/// so a malicious name like "../../Program.cs" can never reach the file system.
///
/// Visibility rule: files uploaded by the requester describe the job and are public like the gig;
/// files uploaded by the provider are work results and only the two participants may open them.
/// </summary>
public class GigAttachment
{
    public const int MaxFileNameLength = 200;

    public int Id { get; set; }

    public int GigId { get; set; }
    public Gig Gig { get; set; } = null!;

    [Required]
    public string UploaderId { get; set; } = string.Empty;
    public User Uploader { get; set; } = null!;

    /// <summary>The name the user's file had (display/download only, never used as a path).</summary>
    [Required, MaxLength(MaxFileNameLength)]
    public string OriginalFileName { get; set; } = string.Empty;

    /// <summary>Server-generated name on disk: "{guid}{ext}".</summary>
    [Required, MaxLength(64)]
    public string StoredFileName { get; set; } = string.Empty;

    /// <summary>Decided by the server from the (whitelisted) extension, not taken from the browser.</summary>
    [Required, MaxLength(100)]
    public string ContentType { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    public bool IsImage { get; set; }

    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
}
