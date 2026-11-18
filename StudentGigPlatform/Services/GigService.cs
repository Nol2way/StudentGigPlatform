using Microsoft.EntityFrameworkCore;
using StudentGigPlatform.Models;
using StudentGigPlatform.ViewModels;

namespace StudentGigPlatform.Services;

/// <inheritdoc cref="IGigService"/>
public class GigService : IGigService
{
    private const int MaxListSize = 100;

    private readonly ApplicationDbContext _db;

    public GigService(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<GigListViewModel> GetGigListAsync(string? currentUserId, string? search, string? scope, CancellationToken ct = default)
    {
        var showMine = scope == GigListViewModel.ScopeMine && currentUserId is not null;
        var showSaved = scope == GigListViewModel.ScopeSaved && currentUserId is not null;

        // WHY AsNoTracking? Read-only pages don't need EF's change tracker, so queries are faster
        // and use less memory.
        IQueryable<Gig> query = _db.Gigs.AsNoTracking();

        if (showMine)
            query = query.Where(g => g.RequesterId == currentUserId || g.ProviderId == currentUserId);
        else if (showSaved)
            // Saved gigs are shown in every status, so the student can see what happened to them.
            query = query.Where(g => g.Bookmarks.Any(b => b.UserId == currentUserId));
        else
            query = query.Where(g => g.Status == GigStatus.Open);

        if (!string.IsNullOrWhiteSpace(search))
        {
            // Parameterised LIKE (with escaped wildcards): user input never becomes SQL text,
            // which rules out SQL injection.
            var pattern = $"%{EscapeLike(search.Trim())}%";
            query = query.Where(g =>
                EF.Functions.Like(g.Title, pattern, "\\") ||
                EF.Functions.Like(g.Description, pattern, "\\") ||
                (g.Category != null && EF.Functions.Like(g.Category, pattern, "\\")));
        }

        // WHY project with Select into a ViewModel? SQL fetches only the columns the view needs,
        // and the view can never touch the entity (or its navigation properties) directly.
        var gigs = await query
            .OrderByDescending(g => g.CreatedAt)
            .Take(MaxListSize)
            .Select(g => new GigSummaryViewModel
            {
                Id = g.Id,
                Title = g.Title,
                Category = g.Category,
                ShortDescription = g.Description.Length > 160 ? g.Description.Substring(0, 160) + "…" : g.Description,
                Reward = g.Reward,
                Currency = g.Currency,
                Status = g.Status,
                RequesterName = g.Requester.DisplayName != "" ? g.Requester.DisplayName : g.Requester.UserName!,
                ApplicationCount = g.Applications.Count,
                // Count only the files everyone may see (the requester's), like on the details page.
                AttachmentCount = g.Attachments.Count(a => a.UploaderId == g.RequesterId),
                CreatedAt = g.CreatedAt,
                IsMine = g.RequesterId == currentUserId,
                IsBookmarked = currentUserId != null && g.Bookmarks.Any(b => b.UserId == currentUserId)
            })
            .ToListAsync(ct);

        return new GigListViewModel
        {
            Gigs = gigs,
            Search = search,
            Scope = showMine ? GigListViewModel.ScopeMine : showSaved ? GigListViewModel.ScopeSaved : GigListViewModel.ScopeOpen,
            IsAuthenticated = currentUserId is not null
        };
    }

    public async Task<GigDetailsViewModel?> GetGigDetailsAsync(int gigId, string? currentUserId, CancellationToken ct = default)
    {
        var gig = await _db.Gigs
            .AsNoTracking()
            .Where(g => g.Id == gigId)
            .Select(g => new
            {
                g.Id, g.Title, g.Description, g.Category, g.Reward, g.Currency, g.Status, g.CreatedAt,
                g.RequesterId, g.ProviderId,
                RequesterName = g.Requester.DisplayName != "" ? g.Requester.DisplayName : g.Requester.UserName!,
                ProviderName = g.Provider == null ? null : (g.Provider.DisplayName != "" ? g.Provider.DisplayName : g.Provider.UserName),
                IsBookmarked = currentUserId != null && g.Bookmarks.Any(b => b.UserId == currentUserId)
            })
            .FirstOrDefaultAsync(ct);

        if (gig is null) return null;

        var isRequester = currentUserId is not null && gig.RequesterId == currentUserId;
        var isProvider = currentUserId is not null && gig.ProviderId == currentUserId;

        var hasApplied = currentUserId is not null && !isRequester &&
                         await _db.GigApplications.AnyAsync(a => a.GigId == gigId && a.ApplicantId == currentUserId, ct);

        // Privacy rule: only the requester may read the applicants' messages.
        IReadOnlyList<GigApplicationViewModel> applications = Array.Empty<GigApplicationViewModel>();
        if (isRequester)
        {
            applications = await _db.GigApplications
                .AsNoTracking()
                .Where(a => a.GigId == gigId)
                .OrderBy(a => a.AppliedAt)
                .Select(a => new GigApplicationViewModel
                {
                    Id = a.Id,
                    ApplicantName = a.Applicant.DisplayName != "" ? a.Applicant.DisplayName : a.Applicant.UserName!,
                    Message = a.Message,
                    Status = a.Status,
                    AppliedAt = a.AppliedAt
                })
                .ToListAsync(ct);
        }

        return new GigDetailsViewModel
        {
            Id = gig.Id,
            Title = gig.Title,
            Description = gig.Description,
            Category = gig.Category,
            Reward = gig.Reward,
            Currency = gig.Currency,
            Status = gig.Status,
            CreatedAt = gig.CreatedAt,
            RequesterName = gig.RequesterName,
            ProviderName = gig.ProviderName,
            IsRequester = isRequester,
            IsProvider = isProvider,
            HasApplied = hasApplied,
            CanApply = currentUserId is not null && !isRequester && !hasApplied && gig.Status == GigStatus.Open,
            Applications = applications,
            ApplyForm = new ApplyGigViewModel { GigId = gig.Id },
            IsBookmarked = gig.IsBookmarked,
            CanUpload = AttachmentService.CanUpload(gig.RequesterId, gig.ProviderId, gig.Status, currentUserId)
        };
    }

    public async Task<CreateGigViewModel> GetCreateFormAsync(string userId, CancellationToken ct = default)
    {
        // One query for all three balances the form shows.
        var wallet = await _db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.CreditBalance, u.TestBalance })
            .FirstOrDefaultAsync(ct);

        return new CreateGigViewModel
        {
            AvailableCredits = wallet?.CreditBalance ?? 0,
            AvailableTestMoney = wallet?.TestBalance ?? 0m
        };
    }

    public async Task<ServiceResult> ApplyAsync(ApplyToGigCommand command, string applicantId, CancellationToken ct = default)
    {
        var gig = await _db.Gigs.AsNoTracking()
            .Where(g => g.Id == command.GigId)
            .Select(g => new { g.RequesterId, g.Status })
            .FirstOrDefaultAsync(ct);

        if (gig is null) return ServiceResult.Fail("Gig not found.");
        if (gig.RequesterId == applicantId) return ServiceResult.Fail("You can't apply to your own gig.");
        if (gig.Status != GigStatus.Open) return ServiceResult.Fail("This gig is no longer accepting applications.");
        if (await _db.GigApplications.AnyAsync(a => a.GigId == command.GigId && a.ApplicantId == applicantId, ct))
            return ServiceResult.Fail("You have already applied to this gig.");

        // The checks above only give friendly messages; they can be stale by the time we insert
        // (the requester may accept someone or cancel in between). The transaction below is the
        // real guarantee, and the execution strategy keeps it compatible with retrying providers.
        var strategy = _db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            // "Touch" the gig row with a guarded UPDATE that changes nothing:
            //   UPDATE Gigs SET Status = Open WHERE Id = @id AND Status = Open
            // 0 rows  -> the gig was accepted/cancelled a moment ago: refuse.
            // 1 row   -> we now hold the write lock on that gig until COMMIT, so Accept/Cancel (which
            //            update the same row) must wait and will then see, and reject, this application.
            // Without it an application could slip in after "reject all other applicants" ran and
            // stay Pending forever on a gig that is no longer open.
            var stillOpen = await _db.Gigs
                .Where(g => g.Id == command.GigId && g.Status == GigStatus.Open)
                .ExecuteUpdateAsync(s => s.SetProperty(g => g.Status, GigStatus.Open), ct);

            if (stillOpen == 0)
                return ServiceResult.Fail("This gig is no longer accepting applications.");   // dispose = ROLLBACK

            _db.GigApplications.Add(new GigApplication
            {
                GigId = command.GigId,
                ApplicantId = applicantId,
                Message = string.IsNullOrWhiteSpace(command.Message) ? null : command.Message.Trim(),
                Status = ApplicationStatus.Pending,
                AppliedAt = DateTime.UtcNow
            });

            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                _db.ChangeTracker.Clear();
                await transaction.RollbackAsync(ct);

                // A double-click can get past the "already applied" check; the UNIQUE (GigId, ApplicantId)
                // index is the real guarantee. Integrity is enforced by the database, not only by C# code.
                var alreadyApplied = await _db.GigApplications.AsNoTracking()
                    .AnyAsync(a => a.GigId == command.GigId && a.ApplicantId == applicantId, ct);
                if (alreadyApplied)
                    return ServiceResult.Fail("You have already applied to this gig.");
                throw;
            }

            await transaction.CommitAsync(ct);
            return ServiceResult.Ok();
        });
    }

    private static string EscapeLike(string input) =>
        input.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
