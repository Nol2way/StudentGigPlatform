using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using StudentGigPlatform.Models;
using StudentGigPlatform.ViewModels;

namespace StudentGigPlatform.Services;

/// <inheritdoc cref="IChatService"/>
public class ChatService : IChatService
{
    private const int HistoryLimit = 200;

    private readonly ApplicationDbContext _db;
    private readonly IStringLocalizer<SharedResource> _L;

    public ChatService(ApplicationDbContext db, IStringLocalizer<SharedResource> localizer)
    {
        _db = db;
        _L = localizer;
    }

    public Task<bool> CanAccessChatAsync(int gigId, string userId, CancellationToken ct = default) =>
        _db.Gigs.AnyAsync(g => g.Id == gigId
                               && (g.RequesterId == userId || g.ProviderId == userId)
                               && (g.Status == GigStatus.InProgress || g.Status == GigStatus.Completed), ct);

    public async Task<ChatViewModel?> GetChatAsync(int gigId, string userId, CancellationToken ct = default)
    {
        var gig = await _db.Gigs.AsNoTracking()
            .Where(g => g.Id == gigId
                        && (g.RequesterId == userId || g.ProviderId == userId)
                        && (g.Status == GigStatus.InProgress || g.Status == GigStatus.Completed))
            .Select(g => new
            {
                g.Id, g.Title, g.Status, g.RequesterId,
                RequesterName = g.Requester.DisplayName != "" ? g.Requester.DisplayName : g.Requester.UserName!,
                ProviderName = g.Provider!.DisplayName != "" ? g.Provider.DisplayName : g.Provider.UserName!
            })
            .FirstOrDefaultAsync(ct);

        if (gig is null) return null;

        // Take the latest N messages, then flip back to chronological order for display.
        var messages = await _db.ChatMessages.AsNoTracking()
            .Where(m => m.GigId == gigId)
            .OrderByDescending(m => m.Id)
            .Take(HistoryLimit)
            .Select(ToViewModel)
            .ToListAsync(ct);
        messages.Reverse();

        return new ChatViewModel
        {
            GigId = gig.Id,
            GigTitle = gig.Title,
            CurrentUserId = userId,
            OtherPartyName = gig.RequesterId == userId ? gig.ProviderName : gig.RequesterName,
            IsReadOnly = gig.Status != GigStatus.InProgress,
            Messages = messages
        };
    }

    public async Task<ServiceResult<ChatMessageViewModel>> SaveMessageAsync(int gigId, string senderId, string content, CancellationToken ct = default)
    {
        content = content?.Trim() ?? string.Empty;
        if (content.Length == 0)
            return ServiceResult<ChatMessageViewModel>.Fail(_L["Message cannot be empty."]);
        if (content.Length > ChatMessage.MaxLength)
            return ServiceResult<ChatMessageViewModel>.Fail(_L["Message cannot exceed {0} characters.", ChatMessage.MaxLength]);

        // Sending is only allowed while the gig is actually in progress.
        var allowed = await _db.Gigs.AnyAsync(g => g.Id == gigId
                                                  && g.Status == GigStatus.InProgress
                                                  && (g.RequesterId == senderId || g.ProviderId == senderId), ct);
        if (!allowed)
            return ServiceResult<ChatMessageViewModel>.Fail(_L["This chat is closed."]);

        var message = new ChatMessage { GigId = gigId, SenderId = senderId, Content = content, SentAt = DateTime.UtcNow };
        _db.ChatMessages.Add(message);
        await _db.SaveChangesAsync(ct);

        var senderName = await _db.Users.AsNoTracking()
            .Where(u => u.Id == senderId)
            .Select(u => u.DisplayName != "" ? u.DisplayName : u.UserName!)
            .FirstAsync(ct);

        return ServiceResult<ChatMessageViewModel>.Ok(new ChatMessageViewModel
        {
            Id = message.Id,
            SenderId = senderId,
            SenderName = senderName,
            Content = message.Content,
            SentAt = message.SentAt
        });
    }

    private static readonly System.Linq.Expressions.Expression<Func<ChatMessage, ChatMessageViewModel>> ToViewModel = m =>
        new ChatMessageViewModel
        {
            Id = m.Id,
            SenderId = m.SenderId,
            SenderName = m.Sender.DisplayName != "" ? m.Sender.DisplayName : m.Sender.UserName!,
            Content = m.Content,
            SentAt = m.SentAt
        };
}
