using System.ComponentModel.DataAnnotations;

namespace StudentGigPlatform.Models;

public enum ApplicationStatus
{
    Pending = 0,
    Accepted = 1,
    Rejected = 2
}

/// <summary>A student's application to work on a gig. One per (gig, applicant) pair.</summary>
public class GigApplication
{
    public int Id { get; set; }

    public int GigId { get; set; }
    public Gig Gig { get; set; } = null!;

    [Required]
    public string ApplicantId { get; set; } = string.Empty;
    public User Applicant { get; set; } = null!;

    [MaxLength(1000)]
    public string? Message { get; set; }

    public ApplicationStatus Status { get; set; } = ApplicationStatus.Pending;

    public DateTime AppliedAt { get; set; } = DateTime.UtcNow;
}
