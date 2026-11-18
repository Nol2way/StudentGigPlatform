using StudentGigPlatform.ViewModels;

namespace StudentGigPlatform.Services;

/// <summary>
/// One uploaded file as the service layer sees it. The controller maps ASP.NET's IFormFile to this,
/// so the service does not depend on the HTTP/UI layer (same idea as the command DTOs in GigCommands.cs).
/// </summary>
public sealed record FileUpload(string FileName, long Length, Func<Stream> OpenReadStream);

/// <summary>A file ready to be streamed back to the browser.</summary>
public sealed record AttachmentFile(string PhysicalPath, string ContentType, string DownloadName, bool IsImage);

/// <summary>Files and images attached to gigs: validate, store, list, serve and delete.</summary>
public interface IAttachmentService
{
    /// <summary>Checks count, size, extension and file signature without saving anything.
    /// Used before a gig is created so a bad file can't leave a half-finished gig behind.</summary>
    Task<ServiceResult> ValidateAsync(IReadOnlyList<FileUpload> files, int alreadyAttached = 0, CancellationToken ct = default);

    /// <summary>Stores the files for a gig. Only the requester (while Open/In progress) or the provider
    /// (while In progress) may upload.</summary>
    Task<ServiceResult<int>> UploadAsync(int gigId, string userId, IReadOnlyList<FileUpload> files, CancellationToken ct = default);

    /// <summary>Attachments of a gig that <paramref name="currentUserId"/> is allowed to see.</summary>
    Task<IReadOnlyList<AttachmentViewModel>> GetForGigAsync(int gigId, string? currentUserId, CancellationToken ct = default);

    /// <summary>The file to stream, or null if it doesn't exist or the user may not open it.</summary>
    Task<AttachmentFile?> GetFileAsync(int attachmentId, string? currentUserId, CancellationToken ct = default);

    /// <summary>Deletes an attachment. Only its uploader may, and only while the gig is still active.
    /// Returns the gig id so the caller can redirect back.</summary>
    Task<ServiceResult<int>> DeleteAsync(int attachmentId, string userId, CancellationToken ct = default);
}
