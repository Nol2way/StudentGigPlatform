using StudentGigPlatform.ViewModels;

namespace StudentGigPlatform.Services;

/// <summary>
/// Read side of the gig module plus applying to a gig (which moves no money).
/// State changes that involve escrow live in <see cref="IGigTransactionService"/>.
///
/// WHY program against an interface?
///   Controllers depend on the abstraction, not the EF Core implementation (Dependency Inversion).
///   This allows the implementation to be swapped or mocked in unit tests without touching controllers.
/// </summary>
public interface IGigService
{
    Task<GigListViewModel> GetGigListAsync(string? currentUserId, string? search, string? scope, CancellationToken ct = default);

    Task<GigDetailsViewModel?> GetGigDetailsAsync(int gigId, string? currentUserId, CancellationToken ct = default);

    Task<CreateGigViewModel> GetCreateFormAsync(string userId, CancellationToken ct = default);

    Task<ServiceResult> ApplyAsync(ApplyGigViewModel model, string applicantId, CancellationToken ct = default);
}
