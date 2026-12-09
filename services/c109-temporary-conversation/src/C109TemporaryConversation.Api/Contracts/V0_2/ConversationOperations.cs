// SPDX-License-Identifier: MIT
using C109TemporaryConversation.Api.Contracts;
using C109TemporaryConversation.Api.Conversations;

namespace C109TemporaryConversation.Api.Contracts.V0_2;

public sealed class GetCurrentConversation(ConversationService service) : IGetCurrentConversation
{
    public Task<ConversationId?> GetCurrentAsync(
        ConversationScope scope, CancellationToken cancellationToken) =>
        service.GetCurrentAsync(scope, cancellationToken);
}

public sealed class StartNewConversation(ConversationService service) : IStartNewConversation
{
    public Task<ConversationId> StartNewAsync(
        ConversationScope scope, CancellationToken cancellationToken) =>
        service.StartNewAsync(scope, cancellationToken);
}

public sealed class GetConversationHistory(ConversationService service) : IGetConversationHistory
{
    public Task<IReadOnlyList<ConversationMessage>> GetHistoryAsync(
        ConversationId conversationId, int limit, CancellationToken cancellationToken) =>
        service.GetHistoryAsync(conversationId, limit, cancellationToken);
}

public sealed class RecordConversationHistory(ConversationService service) : IRecordConversationHistory
{
    public Task<InteractionId> RecordHistoryAsync(
        ConversationId conversationId, InteractionId interactionId, ConversationTurn turn,
        CancellationToken cancellationToken) =>
        service.RecordHistoryAsync(conversationId, interactionId, turn, cancellationToken);
}
