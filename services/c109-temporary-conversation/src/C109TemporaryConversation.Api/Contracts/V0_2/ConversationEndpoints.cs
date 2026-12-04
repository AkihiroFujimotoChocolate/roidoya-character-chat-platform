// SPDX-License-Identifier: MIT
using C109TemporaryConversation.Api.Contracts;
using C109TemporaryConversation.Api.Conversations;

namespace C109TemporaryConversation.Api.Contracts.V0_2;

public static class ConversationEndpoints
{
    public static void MapConversationEndpoints(this WebApplication app)
    {
        app.MapPost("/core/v0.2/get-current-conversation", async (
            ScopeRequest request,
            IConversationContractResolver resolver,
            CancellationToken cancellationToken) =>
        {
            var scope = request.ToDomain();
            var conversationId = await resolver.Resolve<IGetCurrentConversation>("0.2")
                .GetCurrentAsync(scope, cancellationToken);
            return new GetCurrentConversationResponse(new ConversationResponse(conversationId?.Value));
        });

        app.MapPost("/core/v0.2/start-new-conversation", async (
            ScopeRequest request,
            IConversationContractResolver resolver,
            CancellationToken cancellationToken) =>
        {
            var scope = request.ToDomain();
            var conversationId = await resolver.Resolve<IStartNewConversation>("0.2")
                .StartNewAsync(scope, cancellationToken);
            return new StartNewConversationResponse(new ConversationResponse(conversationId.Value));
        });

        app.MapPost("/core/v0.2/get-conversation-history", async (
            GetConversationHistoryRequest request,
            IConversationContractResolver resolver,
            CancellationToken cancellationToken) =>
        {
            if (request.Limit <= 0)
                throw new BadHttpRequestException("limit must be a positive integer.");
            var conversationId = request.Conversation.ToConversationId();
            var messages = await resolver.Resolve<IGetConversationHistory>("0.2")
                .GetHistoryAsync(conversationId, request.Limit, cancellationToken);
            return new GetConversationHistoryResponse(messages.ToResponse());
        });

        app.MapPost("/core/v0.2/record-conversation-history", async (
            RecordConversationHistoryRequest request,
            IConversationContractResolver resolver,
            CancellationToken cancellationToken) =>
        {
            var conversationId = request.Conversation.ToConversationId();
            var turn = request.ToDomain();
            var interactionId = new InteractionId(request.InteractionId);
            var recordedInteractionId = await resolver.Resolve<IRecordConversationHistory>("0.2")
                .RecordHistoryAsync(conversationId, interactionId, turn, cancellationToken);
            return new RecordConversationHistoryResponse(recordedInteractionId.Value);
        });
    }
}
