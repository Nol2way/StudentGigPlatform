using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using StudentGigPlatform.Models;
using StudentGigPlatform.ViewModels;

namespace StudentGigPlatform.Services;

/// <inheritdoc cref="IGigService"/>
public class GigService : IGigService
{
    private const int MaxListSize = 100;

    private readonly ApplicationDbContext _db;
    private readonly IStringLocalizer<SharedResource> _L;

    public GigService(ApplicationDbContext db, IStringLocalizer<SharedResource> localizer)
    {
        _db = db;
        _L = localizer;
    }

    public async Task<GigListViewModel> GetGigListAsync(string? currentUserId, string? search, string? scope, CancellationToken ct = default)
    {
        var showMine = scope == GigListViewModel.ScopeMine && currentUserId is not null;

        // WHY AsNoTracking? Read-only pages don't need EF's change tracker, so queries are faster
        // and use less memory.
        IQueryable<Gig> query = _db.Gigs.AsNoTracking();

        query = showMine
            ? query.Where(g => g.RequesterId == currentUserId || g.ProviderId == currentUserId)
            : query.Where(g => g.Status == GigStatus.Open);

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
                Status = g.Status,
                RequesterName = g.Requester.DisplayName != "" ? g.Requester.DisplayName : g.Requester.UserName!,
                ApplicationCount = g.Applications.Count,
                CreatedAt = g.CreatedAt,
                IsMine = g.RequesterId == currentUserId
            })
            .ToListAsync(ct);

        return new GigListViewModel
        {
            Gigs = gigs,
            Search = search,
            Scope = showMine ? GigListViewModel.ScopeMine : GigListViewModel.ScopeOpen,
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
                g.Id, g.Title, g.Description, g.Category, g.Reward, g.Status, g.CreatedAt,
                g.RequesterId, g.ProviderId,
                RequesterName = g.Requester.DisplayName != "" ? g.Requester.DisplayName : g.Requester.UserName!,
                ProviderName = g.Provider == null ? null : (g.Provider.DisplayName != "" ? g.Provider.DisplayName : g.Provider.UserName)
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
            Status = gig.Status,
            CreatedAt = gig.CreatedAt,
            RequesterName = gig.RequesterName,
            ProviderName = gig.ProviderName,
            IsRequester = isRequester,
            IsProvider = isProvider,
            HasApplied = hasApplied,
            CanApply = currentUserId is not null && !isRequester && !hasApplied && gig.Status == GigStatus.Open,
            Applications = applications,
            ApplyForm = new ApplyGigViewModel { GigId = gig.Id }
        };
    }

    public async Task<CreateGigViewModel> GetCreateFormAsync(string userId, CancellationToken ct = default) =>
        new()
        {
            AvailableCredits = await _db.Users.Where(u => u.Id == userId).Select(u => u.CreditBalance).FirstOrDefaultAsync(ct)
        };

    public async Task<ServiceResult> ApplyAsync(ApplyGigViewModel model, string applicantId, CancellationToken ct = default)
    {
        var gig = await _db.Gigs.AsNoTracking()
            .Where(g => g.Id == model.GigId)
            .Select(g => new { g.RequesterId, g.Status })
            .FirstOrDefaultAsync(ct);

        if (gig is null) return ServiceResult.Fail(_L["Gig not found."]);
        if (gig.RequesterId == applicantId) return ServiceResult.Fail(_L["You can't apply to your own gig."]);
        if (gig.Status != GigStatus.Open) return ServiceResult.Fail(_L["This gig is no longer accepting applications."]);
        if (await _db.GigApplications.AnyAsync(a => a.GigId == model.GigId && a.ApplicantId == applicantId, ct))
            return ServiceResult.Fail(_L["You have already applied to this gig."]);

        _db.GigApplications.Add(new GigApplication
        {
            GigId = model.GigId,
            ApplicantId = applicantId,
            Message = string.IsNullOrWhiteSpace(model.Message) ? null : model.Message.Trim(),
            Status = ApplicationStatus.Pending,
            AppliedAt = DateTime.UtcNow
        });

        try
        {
            // A single INSERT with no money involved: SaveChanges' implicit transaction is enough.
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            _db.ChangeTracker.Clear();

            // The check above can race with a double-click; the UNIQUE (GigId, ApplicantId) index is
            // the real guarantee. Integrity is enforced by the database, not only by C# code.
            var alreadyApplied = await _db.GigApplications.AsNoTracking()
                .AnyAsync(a => a.GigId == model.GigId && a.ApplicantId == applicantId, ct);
            if (alreadyApplied)
                return ServiceResult.Fail(_L["You have already applied to this gig."]);
            throw;
        }

        return ServiceResult.Ok();
    }

    private static string EscapeLike(string input) =>
        input.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
