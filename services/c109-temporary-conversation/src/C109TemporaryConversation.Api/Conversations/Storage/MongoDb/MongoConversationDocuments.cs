// SPDX-License-Identifier: MIT
using System.Globalization;
using C109TemporaryConversation.Api.Conversations;
using MongoDB.Bson;

namespace C109TemporaryConversation.Api.Conversations.Storage.MongoDb;

internal static class MongoConversationDocuments
{
    public static BsonDocument RouteId(ConversationScope scope) =>
        new()
        {
            { "channel_type", scope.ChannelType },
            { "channel_instance_id", scope.ChannelInstanceId },
            { "actor_id", scope.ActorId },
            { "character_id", scope.CharacterId }
        };

    public static BsonDocument ScopeFields(ConversationScope scope) =>
        new()
        {
            { "origin", new BsonDocument
                {
                    { "channel_type", scope.ChannelType },
                    { "channel_instance_id", scope.ChannelInstanceId }
                }
            },
            { "actor", new BsonDocument("id", scope.ActorId) },
            { "character", new BsonDocument("id", scope.CharacterId) }
        };

    public static ConversationScope ReadScope(BsonDocument document)
    {
        var origin = document["origin"].AsBsonDocument;
        return new ConversationScope(
            origin["channel_type"].AsString,
            origin["channel_instance_id"].AsString,
            document["actor"].AsBsonDocument["id"].AsString,
            document["character"].AsBsonDocument["id"].AsString);
    }

    public static BsonDocument Conversation(
        ConversationScope scope, ConversationId conversationId, DateTime timestamp)
    {
        var document = Base("conversation:" + conversationId.Value, "conversation", scope);
        document.Add("conversation", new BsonDocument("id", conversationId.Value));
        document.Add("created_at", timestamp);
        document.Add("updated_at", timestamp);
        document.Add("started_at", timestamp.ToString("O", CultureInfo.InvariantCulture));
        document.Add("last_sequence", 0L);
        return document;
    }

    public static BsonDocument Message(
        ConversationScope scope,
        ConversationId conversationId,
        InteractionId interactionId,
        ConversationMessage message,
        long sequence,
        DateTime timestamp)
    {
        var documentId = Guid.NewGuid().ToString("D");
        var document = Base("message:" + documentId, "message", scope, documentId);
        document.Add("conversation", new BsonDocument("id", conversationId.Value));
        document.Add("interaction_id", interactionId.Value);
        document.Add("message", new BsonDocument("id", message.Id.Value));
        document.Add("speaker", new BsonDocument
        {
            { "type", message.Speaker.Type == SpeakerType.Actor ? "actor" : "character" },
            { "id", message.Speaker.Id }
        });
        document.Add("content", new BsonArray
        {
            new BsonDocument { { "type", "text" }, { "text", message.Text } }
        });
        document.Add("sequence", sequence);
        document.Add("created_at", timestamp);
        document.Add("updated_at", timestamp);
        if (message.Metadata is not null)
            document.Add("metadata", BsonDocument.Parse(message.Metadata.ToJsonString()));
        return document;
    }

    private static BsonDocument Base(
        string mongoId, string type, ConversationScope scope, string? documentId = null)
    {
        var document = new BsonDocument
        {
            { "_id", mongoId },
            { "id", documentId ?? Guid.NewGuid().ToString("D") },
            { "type", type }
        };
        foreach (var field in ScopeFields(scope))
            document.Add(field.Name, field.Value);
        return document;
    }
}
