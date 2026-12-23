// SPDX-License-Identifier: MIT
using System.Text.Json;
using System.Text.Json.Nodes;
using C109TemporaryConversation.Api.Conversations;

namespace C109TemporaryConversation.Api.Contracts.V0_2;

internal static class ConversationConversions
{
    public static ConversationScope ToDomain(this ScopeRequest request)
    {
        if (request.Origin is null || request.Actor is null || request.Character is null ||
            request.Origin.ChannelType is null || request.Origin.ChannelInstanceId is null ||
            request.Actor.Id is null || request.Character.Id is null)
            throw new BadHttpRequestException("All scope fields are required.");

        return new ConversationScope(
            request.Origin.ChannelType,
            request.Origin.ChannelInstanceId,
            request.Actor.Id,
            request.Character.Id);
    }

    public static ConversationId ToConversationId(this ConversationReferenceRequest request)
    {
        if (request is null || request.Id is null)
            throw new BadHttpRequestException("conversation.id is required.");
        return new ConversationId(request.Id);
    }

    public static ConversationTurn ToDomain(this RecordConversationHistoryRequest request)
    {
        if (request.Conversation is null || request.InteractionId is null || request.Messages is null ||
            request.Messages.Count != 2)
            throw new BadHttpRequestException("Exactly two messages are required.");

        return new ConversationTurn(
            ConvertMessage(request.Messages[0], SpeakerType.Actor),
            ConvertMessage(request.Messages[1], SpeakerType.Character));
    }

    public static IReadOnlyList<HistoryMessageResponse> ToResponse(
        this IReadOnlyList<ConversationMessage> messages) =>
        messages.Select(message => new HistoryMessageResponse(
            message.Id.Value,
            new SpeakerResponse(message.Speaker.Type == SpeakerType.Actor ? "actor" : "character",
                message.Speaker.Id),
            new[] { new ContentResponse("text", message.Text) },
            message.Metadata)).ToArray();

    private static ConversationMessage ConvertMessage(
        ConversationMessageRequest request, SpeakerType expectedSpeaker)
    {
        if (request is null || request.Id is null || request.Speaker is null ||
            request.Speaker.Id is null || request.Content is null || request.Content.Count != 1 ||
            request.Content[0] is null || request.Content[0].Type != "text" ||
            request.Content[0].Text is null)
            throw new BadHttpRequestException("Each message must contain one text content item.");

        var expectedType = expectedSpeaker == SpeakerType.Actor ? "actor" : "character";
        if (request.Speaker.Type != expectedType)
            throw new BadHttpRequestException($"The message speaker type must be '{expectedType}'.");

        JsonObject? metadata = null;
        if (request.Metadata.ValueKind != JsonValueKind.Undefined)
        {
            if (request.Metadata.ValueKind != JsonValueKind.Object)
                throw new BadHttpRequestException("metadata must be a JSON object.");
            metadata = JsonNode.Parse(request.Metadata.GetRawText())!.AsObject();
        }

        return new ConversationMessage(
            new MessageId(request.Id),
            new ConversationSpeaker(expectedSpeaker, request.Speaker.Id),
            request.Content[0].Text,
            metadata);
    }
}
