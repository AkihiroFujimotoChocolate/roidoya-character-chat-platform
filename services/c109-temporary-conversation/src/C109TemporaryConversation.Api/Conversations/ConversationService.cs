// SPDX-License-Identifier: MIT
using C109TemporaryConversation.Api.Conversations.Storage;

namespace C109TemporaryConversation.Api.Conversations;

public sealed class ConversationService(IConversationStore store)
{
    public Task<ConversationId?> GetCurrentAsync(
        ConversationScope scope, CancellationToken cancellationToken) =>
        store.GetCurrentAsync(scope, cancellationToken);

    public async Task<ConversationId> StartNewAsync(
        ConversationScope scope, CancellationToken cancellationToken)
    {
        var conversationId = new ConversationId(Guid.NewGuid().ToString("D"));
        await store.StartNewAsync(scope, conversationId, cancellationToken);
        return conversationId;
    }

    public Task<IReadOnlyList<ConversationMessage>> GetHistoryAsync(
        ConversationId conversationId, int limit, CancellationToken cancellationToken) =>
        store.GetHistoryAsync(conversationId, limit, cancellationToken);

    public async Task<InteractionId> RecordHistoryAsync(
        ConversationId conversationId, InteractionId interactionId, ConversationTurn turn,
        CancellationToken cancellationToken)
    {
        await store.RecordHistoryAsync(conversationId, interactionId, turn, cancellationToken);
        return interactionId;
    }
}
