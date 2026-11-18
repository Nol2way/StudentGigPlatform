using Microsoft.EntityFrameworkCore;
using StudentGigPlatform.Models;

namespace StudentGigPlatform.Services;

/// <inheritdoc cref="IBookmarkService"/>
public class BookmarkService : IBookmarkService
{
    private readonly ApplicationDbContext _db;

    public BookmarkService(ApplicationDbContext db) => _db = db;

    public async Task<ServiceResult<bool>> ToggleAsync(int gigId, string userId, CancellationToken ct = default)
    {
        if (!await _db.Gigs.AnyAsync(g => g.Id == gigId, ct))
            return ServiceResult<bool>.Fail("Gig not found.");

        // Remove first, as one atomic DELETE. If a row was deleted the gig was saved, so now it's unsaved.
        var removed = await _db.GigBookmarks
            .Where(b => b.GigId == gigId && b.UserId == userId)
            .ExecuteDeleteAsync(ct);
        if (removed > 0) return ServiceResult<bool>.Ok(false);

        _db.GigBookmarks.Add(new GigBookmark { GigId = gigId, UserId = userId, CreatedAt = DateTime.UtcNow });
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // A double-click inserted the same bookmark a moment earlier and the composite primary key
            // rejected the duplicate. The end state ("saved") is what the user wanted anyway.
            _db.ChangeTracker.Clear();
        }
        return ServiceResult<bool>.Ok(true);
    }
}
