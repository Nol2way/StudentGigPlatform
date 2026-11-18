namespace StudentGigPlatform.Services;

/// <summary>Settings for gig attachments (section "Attachments" in appsettings.json).</summary>
public class AttachmentOptions
{
    public const string SectionName = "Attachments";

    /// <summary>Folder for uploaded files, relative to the content root. Deliberately NOT under wwwroot:
    /// files are only reachable through GigController.Attachment, which checks permissions.</summary>
    public string StoragePath { get; set; } = "App_Data/uploads";

    public long MaxFileSizeBytes { get; set; } = 5 * 1024 * 1024;   // 5 MB per file

    public int MaxFilesPerUpload { get; set; } = 5;

    public int MaxFilesPerGig { get; set; } = 10;
}
