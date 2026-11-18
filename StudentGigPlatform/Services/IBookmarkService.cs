namespace StudentGigPlatform.Services;

/// <summary>Bookmarks ("save for later") of gigs.</summary>
public interface IBookmarkService
{
    /// <summary>Adds the bookmark if it doesn't exist, removes it if it does. Returns the new state (true = saved).</summary>
    Task<ServiceResult<bool>> ToggleAsync(int gigId, string userId, CancellationToken ct = default);
}
