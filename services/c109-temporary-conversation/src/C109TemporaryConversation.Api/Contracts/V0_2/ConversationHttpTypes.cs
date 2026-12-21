// SPDX-License-Identifier: MIT
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace C109TemporaryConversation.Api.Contracts.V0_2;

public sealed record ScopeRequest
{
    [JsonPropertyName("origin")]
    public required OriginRequest Origin { get; init; }

    [JsonPropertyName("actor")]
    public required IdRequest Actor { get; init; }

    [JsonPropertyName("character")]
    public required IdRequest Character { get; init; }
}

public sealed record OriginRequest
{
    [JsonPropertyName("channel_type")]
    public required string ChannelType { get; init; }

    [JsonPropertyName("channel_instance_id")]
    public required string ChannelInstanceId { get; init; }
}

public sealed record IdRequest
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }
}

public sealed record ConversationReferenceRequest
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }
}

public sealed record GetConversationHistoryRequest
{
    [JsonPropertyName("conversation")]
    public required ConversationReferenceRequest Conversation { get; init; }

    [JsonPropertyName("limit")]
    public required int Limit { get; init; }
}

public sealed record ConversationMessageRequest
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("speaker")]
    public required SpeakerRequest Speaker { get; init; }

    [JsonPropertyName("content")]
    public required List<ContentRequest> Content { get; init; }

    [JsonPropertyName("metadata")]
    public JsonElement Metadata { get; init; }
}

public sealed record SpeakerRequest
{
    [JsonPropertyName("type")]
    public required string Type { get; init; }

    [JsonPropertyName("id")]
    public required string Id { get; init; }
}

public sealed record ContentRequest
{
    [JsonPropertyName("type")]
    public required string Type { get; init; }

    [JsonPropertyName("text")]
    public required string Text { get; init; }
}

public sealed record RecordConversationHistoryRequest
{
    [JsonPropertyName("conversation")]
    public required ConversationReferenceRequest Conversation { get; init; }

    [JsonPropertyName("interaction_id")]
    public required string InteractionId { get; init; }

    [JsonPropertyName("messages")]
    public required List<ConversationMessageRequest> Messages { get; init; }
}

public sealed record ConversationResponse(
    [property: JsonPropertyName("id")] string? Id);

public sealed record GetCurrentConversationResponse(
    [property: JsonPropertyName("conversation")] ConversationResponse Conversation);

public sealed record StartNewConversationResponse(
    [property: JsonPropertyName("conversation")] ConversationResponse Conversation);

public sealed record HistoryMessageResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("speaker")] SpeakerResponse Speaker,
    [property: JsonPropertyName("content")] IReadOnlyList<ContentResponse> Content,
    [property: JsonPropertyName("metadata")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    JsonObject? Metadata = null);

public sealed record SpeakerResponse(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("id")] string Id);

public sealed record ContentResponse(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("text")] string Text);

public sealed record GetConversationHistoryResponse(
    [property: JsonPropertyName("messages")] IReadOnlyList<HistoryMessageResponse> Messages);

public sealed record RecordConversationHistoryResponse(
    [property: JsonPropertyName("interaction_id")] string InteractionId);
