using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StudentGigPlatform.Models;
using StudentGigPlatform.ViewModels;

namespace StudentGigPlatform.Services;

/// <inheritdoc cref="IAttachmentService"/>
/// <remarks>
/// Security measures for uploads (each one closes a known attack):
///   1. Extension whitelist: no .exe/.html/.svg/.js, nothing the browser could run as code.
///   2. File signature ("magic bytes") check: a virus renamed to photo.jpg is refused, because a real
///      JPEG starts with FF D8 FF.
///   3. Server-chosen file name: a GUID. The user's name is display-only, so "../../x" can't escape the folder.
///   4. Storage outside wwwroot: files are never served as static content, only via a permission check.
///   5. Content-Type comes from the whitelist, never from the browser; plus "nosniff" when serving.
///   6. Size and count limits: one user can't fill the disk.
/// </remarks>
public class AttachmentService : IAttachmentService
{
    private static readonly byte[] ZipSignature = { 0x50, 0x4B, 0x03, 0x04 };

    /// <summary>Allowed extensions -> (content type, is image, accepted signatures). An empty signature
    /// list means "plain text": instead we check that the file contains no NUL bytes.</summary>
    private static readonly Dictionary<string, (string ContentType, bool IsImage, byte[][] Signatures)> Allowed =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".jpg"] = ("image/jpeg", true, new[] { new byte[] { 0xFF, 0xD8, 0xFF } }),
            [".jpeg"] = ("image/jpeg", true, new[] { new byte[] { 0xFF, 0xD8, 0xFF } }),
            [".png"] = ("image/png", true, new[] { new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A } }),
            [".gif"] = ("image/gif", true, new[] { "GIF87a"u8.ToArray(), "GIF89a"u8.ToArray() }),
            [".webp"] = ("image/webp", true, new[] { "RIFF"u8.ToArray() }),   // + "WEBP" at offset 8, checked below
            [".pdf"] = ("application/pdf", false, new[] { "%PDF"u8.ToArray() }),
            [".docx"] = ("application/vnd.openxmlformats-officedocument.wordprocessingml.document", false, new[] { ZipSignature }),
            [".xlsx"] = ("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", false, new[] { ZipSignature }),
            [".pptx"] = ("application/vnd.openxmlformats-officedocument.presentationml.presentation", false, new[] { ZipSignature }),
            [".zip"] = ("application/zip", false, new[] { ZipSignature }),
            [".txt"] = ("text/plain; charset=utf-8", false, Array.Empty<byte[]>()),
        };

    public static string AllowedExtensionsForDisplay => string.Join(", ", Allowed.Keys.Where(k => k != ".jpeg"));

    /// <summary>For the file input's accept="..." attribute (a convenience; the server re-checks everything).</summary>
    public static string AcceptAttribute => string.Join(",", Allowed.Keys);

    private readonly ApplicationDbContext _db;
    private readonly AttachmentOptions _options;
    private readonly string _root;
    private readonly ILogger<AttachmentService> _logger;

    public AttachmentService(ApplicationDbContext db, IOptions<AttachmentOptions> options, IWebHostEnvironment env,
        ILogger<AttachmentService> logger)
    {
        _db = db;
        _options = options.Value;
        _logger = logger;
        _root = Path.GetFullPath(Path.Combine(env.ContentRootPath, _options.StoragePath));
    }

    public async Task<ServiceResult> ValidateAsync(IReadOnlyList<FileUpload> files, int alreadyAttached = 0, CancellationToken ct = default)
    {
        if (files.Count == 0) return ServiceResult.Fail("Please choose at least one file.");
        if (files.Count > _options.MaxFilesPerUpload)
            return ServiceResult.Fail("You can upload at most {0} files at a time.", _options.MaxFilesPerUpload);
        if (alreadyAttached + files.Count > _options.MaxFilesPerGig)
            return ServiceResult.Fail("A gig can have at most {0} attachments.", _options.MaxFilesPerGig);

        var maxMb = _options.MaxFileSizeBytes / (1024 * 1024);
        foreach (var file in files)
        {
            var name = Path.GetFileName(file.FileName);
            if (file.Length == 0) return ServiceResult.Fail("The file \"{0}\" is empty.", name);
            if (file.Length > _options.MaxFileSizeBytes)
                return ServiceResult.Fail("The file \"{0}\" is larger than {1} MB.", name, maxMb);

            var ext = Path.GetExtension(name);
            if (!Allowed.TryGetValue(ext, out var rule))
                return ServiceResult.Fail("The file type of \"{0}\" is not allowed. Allowed: {1}", name, AllowedExtensionsForDisplay);

            if (!await ContentMatchesAsync(file, ext, rule.Signatures, ct))
                return ServiceResult.Fail("The content of \"{0}\" does not match its file type.", name);
        }
        return ServiceResult.Ok();
    }

    public async Task<ServiceResult<int>> UploadAsync(int gigId, string userId, IReadOnlyList<FileUpload> files, CancellationToken ct = default)
    {
        var gig = await _db.Gigs.AsNoTracking()
            .Where(g => g.Id == gigId)
            .Select(g => new { g.RequesterId, g.ProviderId, g.Status, Count = g.Attachments.Count })
            .FirstOrDefaultAsync(ct);

        if (gig is null) return ServiceResult<int>.Fail("Gig not found.");
        if (!CanUpload(gig.RequesterId, gig.ProviderId, gig.Status, userId))
            return ServiceResult<int>.Fail("You can't add files to this gig.");

        var valid = await ValidateAsync(files, gig.Count, ct);
        if (!valid.Succeeded) return ServiceResult<int>.Fail(valid.ErrorKey!, valid.ErrorArgs);

        Directory.CreateDirectory(_root);
        var written = new List<string>();
        try
        {
            foreach (var file in files)
            {
                var originalName = Path.GetFileName(file.FileName);
                var ext = Path.GetExtension(originalName).ToLowerInvariant();
                var rule = Allowed[ext];
                var stored = $"{Guid.NewGuid():N}{ext}";
                var path = Path.Combine(_root, stored);

                await using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                await using (var source = file.OpenReadStream())
                {
                    await source.CopyToAsync(target, ct);
                }
                written.Add(path);

                _db.GigAttachments.Add(new GigAttachment
                {
                    GigId = gigId,
                    UploaderId = userId,
                    OriginalFileName = Truncate(originalName, GigAttachment.MaxFileNameLength),
                    StoredFileName = stored,
                    ContentType = rule.ContentType,
                    IsImage = rule.IsImage,
                    SizeBytes = file.Length,
                    UploadedAt = DateTime.UtcNow
                });
            }

            await _db.SaveChangesAsync(ct);
        }
        catch
        {
            // Database and disk must agree: if anything failed, remove the files we already wrote.
            _db.ChangeTracker.Clear();
            foreach (var path in written) TryDelete(path);
            throw;
        }

        _logger.LogInformation("{Count} attachment(s) added to gig {GigId} by {UserId}", files.Count, gigId, userId);
        return ServiceResult<int>.Ok(files.Count);
    }

    public async Task<IReadOnlyList<AttachmentViewModel>> GetForGigAsync(int gigId, string? currentUserId, CancellationToken ct = default)
    {
        var gig = await _db.Gigs.AsNoTracking()
            .Where(g => g.Id == gigId)
            .Select(g => new { g.RequesterId, g.ProviderId, g.Status })
            .FirstOrDefaultAsync(ct);
        if (gig is null) return Array.Empty<AttachmentViewModel>();

        var isParticipant = currentUserId is not null && (gig.RequesterId == currentUserId || gig.ProviderId == currentUserId);
        var canDeleteStatus = gig.Status is GigStatus.Open or GigStatus.InProgress;
        var requesterId = gig.RequesterId;

        return await _db.GigAttachments.AsNoTracking()
            .Where(a => a.GigId == gigId && (isParticipant || a.UploaderId == requesterId))
            .OrderBy(a => a.UploadedAt)
            .Select(a => new AttachmentViewModel
            {
                Id = a.Id,
                FileName = a.OriginalFileName,
                SizeBytes = a.SizeBytes,
                IsImage = a.IsImage,
                UploadedAt = a.UploadedAt,
                UploaderName = a.Uploader.DisplayName != "" ? a.Uploader.DisplayName : a.Uploader.UserName!,
                UploadedByRequester = a.UploaderId == requesterId,
                CanDelete = canDeleteStatus && a.UploaderId == currentUserId
            })
            .ToListAsync(ct);
    }

    public async Task<AttachmentFile?> GetFileAsync(int attachmentId, string? currentUserId, CancellationToken ct = default)
    {
        var a = await _db.GigAttachments.AsNoTracking()
            .Where(x => x.Id == attachmentId)
            .Select(x => new { x.StoredFileName, x.ContentType, x.OriginalFileName, x.IsImage, x.UploaderId, x.Gig.RequesterId, x.Gig.ProviderId })
            .FirstOrDefaultAsync(ct);
        if (a is null) return null;

        var isParticipant = currentUserId is not null && (a.RequesterId == currentUserId || a.ProviderId == currentUserId);
        if (!isParticipant && a.UploaderId != a.RequesterId) return null;   // provider's work: participants only

        var path = Path.Combine(_root, a.StoredFileName);
        if (!IsInsideRoot(path) || !File.Exists(path)) return null;

        return new AttachmentFile(path, a.ContentType, a.OriginalFileName, a.IsImage);
    }

    public async Task<ServiceResult<int>> DeleteAsync(int attachmentId, string userId, CancellationToken ct = default)
    {
        var attachment = await _db.GigAttachments.Include(a => a.Gig).FirstOrDefaultAsync(a => a.Id == attachmentId, ct);
        if (attachment is null) return ServiceResult<int>.Fail("File not found.");
        if (attachment.UploaderId != userId) return ServiceResult<int>.Fail("You can only delete files you uploaded.");
        if (attachment.Gig.Status is not (GigStatus.Open or GigStatus.InProgress))
            return ServiceResult<int>.Fail("Files can't be removed after the gig has ended.");

        var gigId = attachment.GigId;
        var path = Path.Combine(_root, attachment.StoredFileName);
        _db.GigAttachments.Remove(attachment);
        await _db.SaveChangesAsync(ct);
        // After the row is gone: the worst case is an orphan file on disk, never a broken link on the page.
        if (IsInsideRoot(path)) TryDelete(path);

        return ServiceResult<int>.Ok(gigId);
    }

    /// <summary>The requester may add files while the gig is Open or In progress (e.g. extra instructions);
    /// the provider only while In progress (e.g. the finished work).</summary>
    public static bool CanUpload(string requesterId, string? providerId, GigStatus status, string? userId) =>
        userId is not null &&
        ((userId == requesterId && status is GigStatus.Open or GigStatus.InProgress) ||
         (userId == providerId && status == GigStatus.InProgress));

    private static async Task<bool> ContentMatchesAsync(FileUpload file, string ext, byte[][] signatures, CancellationToken ct)
    {
        var header = new byte[512];
        int read;
        await using (var stream = file.OpenReadStream())
        {
            read = await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
        }

        return SignatureMatches(header.AsSpan(0, read), ext, signatures);
    }

    private static bool SignatureMatches(ReadOnlySpan<byte> head, string ext, byte[][] signatures)
    {
        if (signatures.Length == 0) return head.IndexOf((byte)0) < 0;   // text file: no binary content

        foreach (var sig in signatures)
        {
            if (!head.StartsWith(sig)) continue;
            if (ext.Equals(".webp", StringComparison.OrdinalIgnoreCase))
                return head.Length >= 12 && head.Slice(8, 4).SequenceEqual("WEBP"u8);
            return true;
        }
        return false;
    }

    private bool IsInsideRoot(string path) =>
        Path.GetFullPath(path).StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) { _logger.LogWarning(ex, "Could not delete attachment file {Path}", path); }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
