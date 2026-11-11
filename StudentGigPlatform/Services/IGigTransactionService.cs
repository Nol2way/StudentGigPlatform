namespace StudentGigPlatform.Services;

/// <summary>
/// Every operation that changes a gig's state and/or moves credits.
///
/// WHY a separate service from IGigService?
///   Single Responsibility Principle: IGigService answers questions (queries) and handles
///   applications, while this service owns all state transitions that must be ACID.
///   Keeping the money logic in one place makes it easy to audit and to explain:
///   "every credit movement in the system goes through this one class".
///
/// Each command runs inside one explicit EF Core <c>IDbContextTransaction</c>, so the gig status
/// change and the matching credit movement either BOTH happen or NEITHER happens (Atomicity).
/// </summary>
public interface IGigTransactionService
{
    /// <summary>Current spendable credits of a user.</summary>
    Task<int> GetBalanceAsync(string userId, CancellationToken ct = default);

    /// <summary>Open: inserts the gig and moves the reward from the requester's wallet into escrow.</summary>
    Task<ServiceResult<int>> CreateGigWithEscrowAsync(ViewModels.CreateGigViewModel model, string requesterId, CancellationToken ct = default);

    /// <summary>Open -> In Progress: the requester picks one applicant; all other applications are rejected.</summary>
    Task<ServiceResult<int>> AcceptApplicationAsync(int applicationId, string requesterId, CancellationToken ct = default);

    /// <summary>In Progress -> Completed: escrow is released to the provider.</summary>
    Task<ServiceResult> CompleteGigAsync(int gigId, string requesterId, CancellationToken ct = default);

    /// <summary>Open -> Cancelled: escrow is refunded to the requester.</summary>
    Task<ServiceResult> CancelGigAsync(int gigId, string requesterId, CancellationToken ct = default);
}
