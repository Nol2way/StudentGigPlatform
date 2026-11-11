using StudentGigPlatform.ViewModels;

namespace StudentGigPlatform.Services;

/// <summary>Chat persistence and access rules. Used by both GigController (page load) and GigChatHub (live messages).</summary>
public interface IChatService
{
    /// <summary>True if the user is the requester or provider of a gig whose chat is unlocked (InProgress or Completed).</summary>
    Task<bool> CanAccessChatAsync(int gigId, string userId, CancellationToken ct = default);

    /// <summary>Page model with history, or null if the user may not see this chat.</summary>
    Task<ChatViewModel?> GetChatAsync(int gigId, string userId, CancellationToken ct = default);

    /// <summary>Validates and saves a message. Fails if the chat is closed or the user isn't a participant.</summary>
    Task<ServiceResult<ChatMessageViewModel>> SaveMessageAsync(int gigId, string senderId, string content, CancellationToken ct = default);
}
