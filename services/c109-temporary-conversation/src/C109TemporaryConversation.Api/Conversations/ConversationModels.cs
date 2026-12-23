// SPDX-License-Identifier: MIT
using System.Text.Json.Nodes;

namespace C109TemporaryConversation.Api.Conversations;

public readonly record struct ConversationId(string Value);
public readonly record struct InteractionId(string Value);
public readonly record struct MessageId(string Value);

public sealed record ConversationScope(
    string ChannelType, string ChannelInstanceId, string ActorId, string CharacterId);

public enum SpeakerType { Actor, Character }

public sealed record ConversationSpeaker(SpeakerType Type, string Id);
public sealed record ConversationMessage(
    MessageId Id, ConversationSpeaker Speaker, string Text, JsonObject? Metadata = null);
public sealed record ConversationTurn(ConversationMessage Input, ConversationMessage Reply);
