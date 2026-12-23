// SPDX-License-Identifier: MIT
using System.Text.Json.Nodes;
using C109TemporaryConversation.Api.Conversations;
using C109TemporaryConversation.Api.Conversations.Storage;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Driver;

namespace C109TemporaryConversation.Api.Conversations.Storage.MongoDb;

public sealed class MongoConversationStore : IConversationStore
{
    private readonly IMongoClient _client;
    private readonly IMongoCollection<BsonDocument> _conversations;

    public MongoConversationStore(IMongoClient client, string databaseName)
    {
        _client = client;
        _conversations = client.GetDatabase(databaseName).GetCollection<BsonDocument>("conversations");
    }

    public async Task<ConversationId?> GetCurrentAsync(
        ConversationScope scope, CancellationToken cancellationToken)
    {
        var filter = Builders<BsonDocument>.Filter.Eq("_id", MongoConversationDocuments.RouteId(scope));
        var route = await _conversations.Find(filter).FirstOrDefaultAsync(cancellationToken);
        if (route is null)
            return null;

        return new ConversationId(route["conversation"]["id"].AsString);
    }

    public async Task StartNewAsync(
        ConversationScope scope, ConversationId conversationId, CancellationToken cancellationToken)
    {
        var timestamp = DateTime.UtcNow;
        using var session = await _client.StartSessionAsync(cancellationToken: cancellationToken);
        session.StartTransaction();
        try
        {
            await _conversations.InsertOneAsync(
                session,
                MongoConversationDocuments.Conversation(scope, conversationId, timestamp),
                cancellationToken: cancellationToken);

            var routeFilter = Builders<BsonDocument>.Filter.Eq(
                "_id", MongoConversationDocuments.RouteId(scope));
            var routeUpdate = Builders<BsonDocument>.Update
                .Set("conversation.id", conversationId.Value)
                .Set("updated_at", timestamp)
                .SetOnInsert("id", Guid.NewGuid().ToString("D"))
                .SetOnInsert("type", "conversation_route")
                .SetOnInsert("created_at", timestamp)
                .SetOnInsert("origin", MongoConversationDocuments.ScopeFields(scope)["origin"])
                .SetOnInsert("actor", MongoConversationDocuments.ScopeFields(scope)["actor"])
                .SetOnInsert("character", MongoConversationDocuments.ScopeFields(scope)["character"]);
            await _conversations.UpdateOneAsync(
                session, routeFilter, routeUpdate, new UpdateOptions { IsUpsert = true }, cancellationToken);
            await session.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await AbortTransactionAsync(session, cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<ConversationMessage>> GetHistoryAsync(
        ConversationId conversationId, int limit, CancellationToken cancellationToken)
    {
        var conversationFilter = Builders<BsonDocument>.Filter.Eq(
            "_id", "conversation:" + conversationId.Value);
        var conversation = await _conversations.Find(conversationFilter).FirstOrDefaultAsync(cancellationToken);
        if (conversation is null)
            throw new InvalidOperationException($"Conversation '{conversationId.Value}' does not exist.");

        var messageFilter = Builders<BsonDocument>.Filter.Eq("type", "message") &
                            Builders<BsonDocument>.Filter.Eq("conversation.id", conversationId.Value);
        var latestMessages = await _conversations.Find(messageFilter)
            .Sort(Builders<BsonDocument>.Sort.Descending("sequence"))
            .Limit(limit)
            .ToListAsync(cancellationToken);
        latestMessages.Reverse();
        return latestMessages.Select(ReadMessage).ToArray();
    }

    public async Task RecordHistoryAsync(
        ConversationId conversationId,
        InteractionId interactionId,
        ConversationTurn turn,
        CancellationToken cancellationToken)
    {
        var timestamp = DateTime.UtcNow;
        using var session = await _client.StartSessionAsync(cancellationToken: cancellationToken);
        session.StartTransaction();
        try
        {
            var conversationFilter = Builders<BsonDocument>.Filter.Eq(
                "_id", "conversation:" + conversationId.Value);
            var conversation = await _conversations.Find(session, conversationFilter)
                .FirstOrDefaultAsync(cancellationToken);
            if (conversation is null)
                throw new InvalidOperationException($"Conversation '{conversationId.Value}' does not exist.");

            var sequence = conversation["last_sequence"].ToInt64();
            var sequenceFilter = conversationFilter &
                                 Builders<BsonDocument>.Filter.Eq("last_sequence", sequence);
            var update = Builders<BsonDocument>.Update
                .Set("last_sequence", sequence + 2)
                .Set("updated_at", timestamp);
            var updateResult = await _conversations.UpdateOneAsync(
                session, sequenceFilter, update, cancellationToken: cancellationToken);
            if (updateResult.MatchedCount != 1)
            {
                await session.AbortTransactionAsync(cancellationToken);
                throw new InvalidOperationException(
                    $"Conversation '{conversationId.Value}' sequence changed during recording.");
            }

            var scope = MongoConversationDocuments.ReadScope(conversation);
            await _conversations.InsertOneAsync(
                session,
                MongoConversationDocuments.Message(
                    scope, conversationId, interactionId, turn.Input, sequence + 1, timestamp),
                cancellationToken: cancellationToken);
            await _conversations.InsertOneAsync(
                session,
                MongoConversationDocuments.Message(
                    scope, conversationId, interactionId, turn.Reply, sequence + 2, timestamp),
                cancellationToken: cancellationToken);
            await session.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await AbortTransactionAsync(session, cancellationToken);
            throw;
        }
    }

    private static async Task AbortTransactionAsync(
        IClientSessionHandle session, CancellationToken cancellationToken)
    {
        if (!session.IsInTransaction)
            return;

        try
        {
            await session.AbortTransactionAsync(cancellationToken);
        }
        catch
        {
        }
    }

    private static ConversationMessage ReadMessage(BsonDocument document)
    {
        var message = document["message"].AsBsonDocument;
        var speaker = document["speaker"].AsBsonDocument;
        var content = document["content"].AsBsonArray[0].AsBsonDocument;
        var speakerType = speaker["type"].AsString switch
        {
            "actor" => SpeakerType.Actor,
            "character" => SpeakerType.Character,
            var type => throw new InvalidOperationException($"Unknown speaker type '{type}'.")
        };

        var metadata = document.TryGetValue("metadata", out var bsonMetadata)
            ? JsonNode.Parse(bsonMetadata.AsBsonDocument.ToJson(new JsonWriterSettings
            {
                OutputMode = JsonOutputMode.RelaxedExtendedJson
            }))!.AsObject()
            : null;

        return new ConversationMessage(
            new MessageId(message["id"].AsString),
            new ConversationSpeaker(speakerType, speaker["id"].AsString),
            content["text"].AsString,
            metadata);
    }
}
