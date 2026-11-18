using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Localization;
using StudentGigPlatform.Models;
using StudentGigPlatform.Services;

namespace StudentGigPlatform.Hubs;

/// <summary>
/// Real-time chat between a gig's Requester and Provider.
///
/// WHY SignalR instead of AJAX polling?
///   Polling asks the server "anything new?" every few seconds, which wastes requests and adds latency.
///   SignalR keeps one persistent connection (WebSockets, with automatic fallback to Server-Sent
///   Events or Long Polling) and the server PUSHES each message the moment it is sent.
///
/// WHY Groups?
///   Each gig gets its own group "gig-{id}", so a message is delivered only to the two people in
///   that gig, never broadcast to every connected user.
///
/// Flow:
///   1. Browser connects to /hubs/chat (the Identity auth cookie authenticates the connection).
///   2. Client calls JoinGig(id): server re-checks membership, then adds the connection to the group.
///   3. Client calls SendMessage(id, text): server validates + saves via IChatService, then
///      pushes "ReceiveMessage" to the group.
///
/// The hub contains NO database code. It delegates to IChatService, the same N-Tier rule the
/// controllers follow.
/// </summary>
[Authorize(Roles = AppRoles.Student)]
public class GigChatHub : Hub
{
    public const string ReceiveMessageEvent = "ReceiveMessage";

    private readonly IChatService _chat;
    private readonly ILogger<GigChatHub> _logger;
    private readonly IStringLocalizer<SharedResource> _L;

    public GigChatHub(IChatService chat, ILogger<GigChatHub> logger, IStringLocalizer<SharedResource> localizer)
    {
        _chat = chat;
        _logger = logger;
        _L = localizer;
    }

    public static string GroupName(int gigId) => $"gig-{gigId}";

    public async Task JoinGig(int gigId)
    {
        var userId = RequireUserId();

        // Zero-trust: anyone can call JoinGig(anyId) from the browser console, so the server
        // must authorise every call, not just the page that rendered the chat.
        if (!await _chat.CanAccessChatAsync(gigId, userId, Context.ConnectionAborted))
            throw new HubException(_L["You don't have access to this chat."]);

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(gigId), Context.ConnectionAborted);
    }

    public Task LeaveGig(int gigId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(gigId));

    public async Task SendMessage(int gigId, string content)
    {
        var userId = RequireUserId();

        // Persist first, then broadcast: a message that appears on screen is guaranteed to be saved.
        var result = await _chat.SaveMessageAsync(gigId, userId, content, Context.ConnectionAborted);
        if (!result.Succeeded)
            throw new HubException(result.LocalizedError(_L));   // HubException text is safely forwarded to the caller

        await Clients.Group(GroupName(gigId)).SendAsync(ReceiveMessageEvent, result.Value, Context.ConnectionAborted);
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        // SignalR removes the connection from all groups automatically.
        if (exception is not null)
            _logger.LogDebug(exception, "Chat connection {ConnectionId} dropped", Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    /// <summary>UserIdentifier = the Identity user id (NameIdentifier claim) taken from the auth cookie.</summary>
    private string RequireUserId() =>
        Context.UserIdentifier ?? throw new HubException(_L["Not authenticated."]);
}
