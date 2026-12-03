// SPDX-License-Identifier: MIT
using C109TemporaryConversation.Api.Conversations;

namespace C109TemporaryConversation.Api.Contracts;

public interface IConversationContractResolver
{
    TService Resolve<TService>(string apiVersion) where TService : class;
}

public interface IGetCurrentConversation
{
    Task<ConversationId?> GetCurrentAsync(ConversationScope scope, CancellationToken cancellationToken);
}

public interface IStartNewConversation
{
    Task<ConversationId> StartNewAsync(ConversationScope scope, CancellationToken cancellationToken);
}

public interface IGetConversationHistory
{
    Task<IReadOnlyList<ConversationMessage>> GetHistoryAsync(
        ConversationId conversationId, int limit, CancellationToken cancellationToken);
}

public interface IRecordConversationHistory
{
    Task<InteractionId> RecordHistoryAsync(
        ConversationId conversationId, InteractionId interactionId, ConversationTurn turn,
        CancellationToken cancellationToken);
}

public sealed class ConversationContractResolver(IServiceProvider serviceProvider) : IConversationContractResolver
{
    public TService Resolve<TService>(string apiVersion) where TService : class =>
        serviceProvider.GetRequiredKeyedService<TService>(apiVersion);
}
