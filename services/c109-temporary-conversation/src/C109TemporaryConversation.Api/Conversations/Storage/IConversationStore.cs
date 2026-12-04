// SPDX-License-Identifier: MIT
using C109TemporaryConversation.Api.Conversations;

namespace C109TemporaryConversation.Api.Conversations.Storage;

public interface IConversationStore
{
    Task<ConversationId?> GetCurrentAsync(ConversationScope scope, CancellationToken cancellationToken);

    Task StartNewAsync(
        ConversationScope scope, ConversationId conversationId, CancellationToken cancellationToken);

    Task<IReadOnlyList<ConversationMessage>> GetHistoryAsync(
        ConversationId conversationId, int limit, CancellationToken cancellationToken);

    Task RecordHistoryAsync(
        ConversationId conversationId, InteractionId interactionId, ConversationTurn turn,
        CancellationToken cancellationToken);
}
