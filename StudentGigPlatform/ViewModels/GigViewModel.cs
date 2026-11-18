using System.ComponentModel.DataAnnotations;
using StudentGigPlatform.Models;

namespace StudentGigPlatform.ViewModels;

// ViewModels are flat, view-shaped DTOs. Views never receive EF entities, so lazy-loading surprises,
// over-posting and leaking fields like PasswordHash are impossible by construction.

/// <summary>One row/card in the gig list.</summary>
public class GigSummaryViewModel
{
    public int Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Category { get; init; }
    public string ShortDescription { get; init; } = string.Empty;
    public int Reward { get; init; }
    public CurrencyType? Currency { get; init; }
    public GigStatus Status { get; init; }
    public string RequesterName { get; init; } = string.Empty;
    public int ApplicationCount { get; init; }
    public int AttachmentCount { get; init; }
    public DateTime CreatedAt { get; init; }
    public bool IsMine { get; init; }
    public bool IsBookmarked { get; init; }
}

/// <summary>Model for Views/Gig/Index.cshtml.</summary>
public class GigListViewModel
{
    public const string ScopeOpen = "open";
    public const string ScopeMine = "mine";
    public const string ScopeSaved = "saved";

    public IReadOnlyList<GigSummaryViewModel> Gigs { get; init; } = Array.Empty<GigSummaryViewModel>();
    public string? Search { get; init; }
    public string Scope { get; init; } = ScopeOpen;
    public bool IsAuthenticated { get; init; }
}

/// <summary>Form model for posting a new gig (bound from POST, validated by data annotations).</summary>
public class CreateGigViewModel
{
    // Explicit ErrorMessage/Display values are needed for them to be translated
    // (they are looked up in Resources/SharedResource.th.resx; English is the key).
    [Required(ErrorMessage = "The {0} field is required.")]
    [StringLength(120, MinimumLength = 5, ErrorMessage = "{0} must be between {2} and {1} characters.")]
    [Display(Name = "Title")]
    public string Title { get; set; } = string.Empty;

    [Required(ErrorMessage = "The {0} field is required.")]
    [StringLength(4000, MinimumLength = 20, ErrorMessage = "{0} must be between {2} and {1} characters.")]
    [Display(Name = "Description")]
    public string Description { get; set; } = string.Empty;

    [StringLength(60, ErrorMessage = "{0} must be at most {1} characters.")]
    [Display(Name = "Category")]
    public string? Category { get; set; }

    [Range(1, 10_000, ErrorMessage = "Reward must be between 1 and 10,000 credits.")]
    [Display(Name = "Reward")]
    public int Reward { get; set; } = 10;

    /// <summary>How the reward is paid: null = credits (default), or a money wallet.
    /// The service re-validates it; the escrow is always taken from the matching balance.</summary>
    [Display(Name = "Pay with")]
    public CurrencyType? Currency { get; set; }

    /// <summary>Shown on the form so the user knows what they can afford. Not bound from the request.</summary>
    public int AvailableCredits { get; set; }
    public decimal AvailableTestMoney { get; set; }

    /// <summary>One-time token (hidden field) that lets the server refuse a second submit of the same form.</summary>
    public string? SubmissionToken { get; set; }

    /// <summary>Optional files/images sent with the form (multipart/form-data). Validated by IAttachmentService.</summary>
    [Display(Name = "Attachments")]
    public List<IFormFile> Attachments { get; set; } = new();
}

/// <summary>Form model for applying to a gig.</summary>
public class ApplyGigViewModel
{
    public int GigId { get; set; }

    [StringLength(1000, ErrorMessage = "{0} must be at most {1} characters.")]
    [Display(Name = "Message to the requester")]
    public string? Message { get; set; }
}

/// <summary>An application as seen by the gig's requester.</summary>
public class GigApplicationViewModel
{
    public int Id { get; init; }
    public string ApplicantName { get; init; } = string.Empty;
    public string? Message { get; init; }
    public ApplicationStatus Status { get; init; }
    public DateTime AppliedAt { get; init; }
}

/// <summary>Model for Views/Gig/Details.cshtml. The flags tell the view which actions to render;
/// the service still re-checks every rule when the action is actually posted.</summary>
public class GigDetailsViewModel
{
    public int Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string? Category { get; init; }
    public int Reward { get; init; }
    public CurrencyType? Currency { get; init; }
    public GigStatus Status { get; init; }
    public DateTime CreatedAt { get; init; }
    public string RequesterName { get; init; } = string.Empty;
    public string? ProviderName { get; init; }

    public bool IsRequester { get; init; }
    public bool IsProvider { get; init; }
    public bool HasApplied { get; init; }
    public bool CanApply { get; init; }
    public bool CanChat => (IsRequester || IsProvider) && Status is GigStatus.InProgress or GigStatus.Completed;

    /// <summary>Only populated for the requester.</summary>
    public IReadOnlyList<GigApplicationViewModel> Applications { get; init; } = Array.Empty<GigApplicationViewModel>();

    public ApplyGigViewModel ApplyForm { get; init; } = new();

    public bool IsBookmarked { get; init; }

    /// <summary>Files the current user may see (provider deliverables are hidden from non-participants).</summary>
    public IReadOnlyList<AttachmentViewModel> Attachments { get; set; } = Array.Empty<AttachmentViewModel>();
    public bool CanUpload { get; init; }
}

/// <summary>One attached file or image on the gig details page.</summary>
public class AttachmentViewModel
{
    public int Id { get; init; }
    public string FileName { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public bool IsImage { get; init; }
    public DateTime UploadedAt { get; init; }
    public string UploaderName { get; init; } = string.Empty;
    public bool UploadedByRequester { get; init; }
    public bool CanDelete { get; init; }

    public string SizeForDisplay => SizeBytes switch
    {
        < 1024 => $"{SizeBytes} B",
        < 1024 * 1024 => $"{SizeBytes / 1024.0:0.#} KB",
        _ => $"{SizeBytes / (1024.0 * 1024):0.#} MB"
    };

    /// <summary>Bootstrap icon for the file type.</summary>
    public string Icon => System.IO.Path.GetExtension(FileName).ToLowerInvariant() switch
    {
        ".pdf" => "bi-file-earmark-pdf",
        ".docx" => "bi-file-earmark-word",
        ".xlsx" => "bi-file-earmark-excel",
        ".pptx" => "bi-file-earmark-ppt",
        ".zip" => "bi-file-earmark-zip",
        ".txt" => "bi-file-earmark-text",
        _ => IsImage ? "bi-file-earmark-image" : "bi-file-earmark"
    };
}
