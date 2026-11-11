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
    public GigStatus Status { get; init; }
    public string RequesterName { get; init; } = string.Empty;
    public int ApplicationCount { get; init; }
    public DateTime CreatedAt { get; init; }
    public bool IsMine { get; init; }
}

/// <summary>Model for Views/Gig/Index.cshtml.</summary>
public class GigListViewModel
{
    public const string ScopeOpen = "open";
    public const string ScopeMine = "mine";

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
    [Display(Name = "Reward (credits)")]
    public int Reward { get; set; } = 10;

    /// <summary>Shown on the form so the user knows what they can afford. Not bound from the request.</summary>
    public int AvailableCredits { get; set; }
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
}
