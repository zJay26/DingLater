namespace DingLater.Core.Models;

public sealed record StoredMessage(
    Guid Id,
    CapturedMessage Captured,
    InboxState State,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? SnoozedUntil,
    DateTimeOffset UpdatedAt)
{
    public string ConversationKey
    {
        get
        {
            if (Captured.Source == CaptureSourceKind.DingTalkDatabase && !string.IsNullOrEmpty(Captured.SourceIdentity))
            {
                // Stored source identities are account:partition:position:conversationId:messageId.
                // A direct conversation ID can itself contain colons.
                var parts = Captured.SourceIdentity.Split(':', 4);
                if (parts.Length == 4 && parts[0].Length > 0)
                {
                    var messageSeparator = parts[3].LastIndexOf(':');
                    if (messageSeparator > 0)
                    {
                        return $"dingtalk:{parts[0]}:{parts[3][..messageSeparator]}";
                    }
                }
            }

            var conversation = Captured.Conversation.Trim();
            return conversation.Length > 0 ? $"name:{conversation}" : $"sender:{Captured.Sender.Trim()}";
        }
    }
}
