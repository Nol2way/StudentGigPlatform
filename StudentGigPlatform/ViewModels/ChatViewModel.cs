namespace StudentGigPlatform.ViewModels;

/// <summary>A single chat message as sent to the browser (both in the initial page and over SignalR).</summary>
public class ChatMessageViewModel
{
    public long Id { get; init; }
    public string SenderId { get; init; } = string.Empty;
    public string SenderName { get; init; } = string.Empty;
    public string Content { get; init; } = string.Empty;
    public DateTime SentAt { get; init; }
}

/// <summary>Model for Views/Gig/Chat.cshtml.</summary>
public class ChatViewModel
{
    public int GigId { get; init; }
    public string GigTitle { get; init; } = string.Empty;
    public string CurrentUserId { get; init; } = string.Empty;
    public string OtherPartyName { get; init; } = string.Empty;
    /// <summary>False once the gig is completed: history stays visible but sending is disabled.</summary>
    public bool IsReadOnly { get; init; }
    public IReadOnlyList<ChatMessageViewModel> Messages { get; init; } = Array.Empty<ChatMessageViewModel>();
}
