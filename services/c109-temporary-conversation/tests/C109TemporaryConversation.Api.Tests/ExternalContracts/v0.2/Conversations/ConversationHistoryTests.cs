// SPDX-License-Identifier: MIT
// Temporary implementation for the Comic Market 109 (C109) exhibition. This service and the tests
// that verify its external behavior are planned to be deleted and rewritten in the next development phase.

using System.Text.Json;
using C109TemporaryConversation.Api.Tests.Support;
using MongoDB.Bson;
using Xunit;
using Xunit.Abstractions;

namespace C109TemporaryConversation.Api.Tests.ExternalContracts.V0_2.Conversations;

public sealed class ConversationHistoryTests(ITestOutputHelper output)
{
    [Theory(DisplayName = "C02-External-03: return the requested conversation's latest messages in chronological order")]
    [Trait("Case", "C02-External-03")]
    [InlineData("C02-External-03-01", "An existing conversation with no messages returns an empty array.", "B", 2, 0, "")]
    [InlineData("C02-External-03-02", "After B becomes current, return the newest three messages belonging to A.", "A", 3, 4, "2,3,4")]
    [InlineData("C02-External-03-03", "A limit greater than the number of messages returns all four from B.", "B", 5, 4, "1,2,3,4")]
    public async Task GetHistory_ReturnsMessagesFromRequestedConversation(
        string caseId, string condition, string target, int limit, int count, string expectedSequences)
    {
        var scope = ConversationScopeInput.From(caseId);
        await using var host = new CoreTestHost(output, caseId,
            $"{condition} Query the requested conversation and its messages; SDK fixture has {count} messages. HTTP 200, sequences [{expectedSequences}].");
        string preparedId = $"{caseId}:{target}";
        output.WriteLine($"Expected scope={scope.RouteKey}; prepared current references={(target == "A" ? $"{caseId}:A then " : "")}{caseId}:B; conversation={ConversationDocument(preparedId, scope, count)}; target={preparedId}; limit={limit}");
        foreach (int i in Enumerable.Range(1, count))
            output.WriteLine($"Prepared SDK message={PreparedMessageDocument(preparedId, scope, caseId, i)}");
        string id = await GetHistoryTargetAsync(host, scope, caseId, target);
        var targetDocuments = new HistoryTarget(id, scope, count, caseId);
        var messages = Enumerable.Range(1, count)
            .Select(i => PreparedMessageDocument(id, scope, caseId, i))
            .ToArray();

        int start = host.Probe.Calls.Count;
        host.Probe.Read = call =>
        {
            if (targetDocuments.SelectsConversation(call.Filter))
                return targetDocuments.ReadConversation(call);
            Assert.True(targetDocuments.SelectsMessages(call.Filter), $"Unexpected history query: {call.Filter}");
            return PreparedMessageResult(call, messages);
        };
        var gate = host.Probe.ArmRead(call => targetDocuments.SelectsMessages(call.Filter));
        var reply = await host.PostAsync("get-conversation-history", new { conversation = new { id }, limit }, gate);

        var calls = host.Probe.Calls.Skip(start).ToArray();
        Assert.Contains(calls, call => call.Kind == "Find" && targetDocuments.SelectsConversation(call.Filter));
        Assert.Contains(calls, call => call.Kind == "Find" && targetDocuments.SelectsMessages(call.Filter));
        Assert.All(calls, call =>
        {
            Assert.Equal("Find", call.Kind);
            AssertCollection(call, host.DatabaseName);
        });

        Assert.Equal(200, reply.StatusCode);
        var returned = reply.Body.GetProperty("messages").EnumerateArray().ToArray();
        int[] expected = expectedSequences.Length == 0 ? [] : expectedSequences.Split(',').Select(int.Parse).ToArray();
        Assert.Equal(expected.Length, returned.Length);
        for (int i = 0; i < expected.Length; i++)
            AssertHttpMessage(returned[i], MessageFor(caseId, scope, expected[i]));
    }

    [Theory(DisplayName = "C02-External-04: append both messages and update the selected conversation before reporting success")]
    [Trait("Case", "C02-External-04")]
    [InlineData("C02-External-04-01", "Commit both messages to A for each of two distinct initial sequence numbers.", false, 8, 20)]
    [InlineData("C02-External-04-02", "A failed commit of A's two messages cannot produce HTTP 200.", true, 8)]
    public async Task RecordHistory_CommitsTwoMessagesToSpecifiedConversation(
        string caseId, string condition, bool failCommit, params int[] initialSequences)
    {
        var scope = ConversationScopeInput.From(caseId);
        await using var host = new CoreTestHost(output, caseId,
            $"{condition} SDK matches one update, accepts two messages at n+1 and n+2, commits with failure={failCommit} for n={string.Join(",", initialSequences)}.");
        string InteractionId(int n) => n == 20 ? "05b77865-37eb-4a11-a355-e3096ca263f1"
                : failCommit ? "aaa22fdd-75f2-44ff-bb6f-98006ce349a4" : "9491f878-b5c5-4b16-9a6b-6c5901bbd1b5";
        output.WriteLine($"Expected scope={scope.RouteKey}; prepared current references={caseId}:A then {caseId}:B");
        foreach (int n in initialSequences)
        {
            string turn = $"{caseId}-{n}";
            string expectedHttp = failCommit ? "non-200 or injected failure" : $"200 interaction_id={InteractionId(n)}";
            output.WriteLine($"Prepared SDK conversation={ConversationDocument($"{caseId}:A", scope, n)}; expected update={n + 2}; expected HTTP={expectedHttp}");
            output.WriteLine($"Expected inserts: {MessageFor(turn, scope, 1)} at {n+1}, {MessageFor(turn, scope, 2)} at {n+2}, interaction_id={InteractionId(n)}");
        }
        string id = await GetHistoryTargetAsync(host, scope, caseId, "A");
        foreach (int n in initialSequences)
        {
            string sample = $"{caseId}-{n}";
            string interactionId = InteractionId(n);
            var input = MessageFor(sample, scope, 1);
            var answer = MessageFor(sample, scope, 2);
            var targetDocuments = new HistoryTarget(id, scope, n, caseId);
            host.Probe.Read = call =>
            {
                Assert.True(targetDocuments.SelectsConversation(call.Filter), $"Unexpected recording query: {call.Filter}");
                return targetDocuments.ReadConversation(call);
            };

            int start = host.Probe.Calls.Count;
            var gate = host.Probe.ArmCommit(failCommit);
            var reply = await host.PostAsync("record-conversation-history", new
            {
                conversation = new { id },
                interaction_id = interactionId,
                messages = new[] { input, answer }.Select(m => new
                {
                    id = m.Id,
                    speaker = new { type = m.SpeakerType, id = m.SpeakerId },
                    content = new[] { new { type = "text", text = m.Text } }
                }).ToArray()
            }, gate);

            AssertRecordedTurn(host.Probe.Calls.Skip(start).ToArray(), host.DatabaseName,
                targetDocuments, interactionId, n, input, answer);
            if (failCommit)
            {
                if (reply.StatusCode is int status)
                    Assert.NotEqual(200, status);
                else
                    Assert.NotNull(reply.Error); // The host checks the identity of the injected failure.
            }
            else
            {
                Assert.Equal(200, reply.StatusCode);
                Assert.Equal(interactionId, reply.Body.GetProperty("interaction_id").GetString());
            }
        }
    }

    private static async Task<string> GetHistoryTargetAsync(CoreTestHost host, ConversationScopeInput scope, string caseId, string target)
    {
        if (target == "B")
            return await CurrentConversationTests.GetPreparedConversationIdAsync(host, scope, $"{caseId}:B");

        string previous = await CurrentConversationTests.GetPreparedConversationIdAsync(host, scope, $"{caseId}:A");
        await CurrentConversationTests.GetPreparedConversationIdAsync(host, scope, $"{caseId}:B");
        return previous;
    }

    private sealed record Message(string Id, string SpeakerType, string SpeakerId, string Text);

    private static Message MessageFor(string sample, ConversationScopeInput scope, int i) =>
        new($"{sample}:message:{i}", i % 2 == 1 ? "actor" : "character",
            i % 2 == 1 ? scope.ActorId : scope.CharacterId, $"Message {i} / {sample} — 本文");

    private static BsonDocument ConversationDocument(string id, ConversationScopeInput scope, int n) =>
        new()
        {
            { "_id", $"conversation:{id}" }, { "id", "213caf21-70b3-4269-8502-28824625097b" },
            { "type", "conversation" }, { "conversation", new BsonDocument("id", id) },
            { "origin", new BsonDocument { { "channel_type", scope.ChannelType }, { "channel_instance_id", scope.ChannelInstanceId } } },
            { "actor", new BsonDocument("id", scope.ActorId) }, { "character", new BsonDocument("id", scope.CharacterId) },
            { "last_sequence", n }, { "started_at", "2026-12-01T00:00:00Z" }
        };

    internal static BsonDocument PreparedMessageDocument(string id, ConversationScopeInput scope, string sample, int sequence)
    {
        var message = MessageFor(sample, scope, sequence);
        string storageId = $"a473b472-1fbe-4780-9b86-{sequence:D12}";
        return new BsonDocument
        {
            { "_id", $"message:{storageId}" }, { "id", storageId }, { "type", "message" },
            { "conversation", new BsonDocument("id", id) }, { "message", new BsonDocument("id", message.Id) },
            { "origin", new BsonDocument { { "channel_type", scope.ChannelType }, { "channel_instance_id", scope.ChannelInstanceId } } },
            { "actor", new BsonDocument("id", scope.ActorId) }, { "character", new BsonDocument("id", scope.CharacterId) },
            { "speaker", new BsonDocument { { "type", message.SpeakerType }, { "id", message.SpeakerId } } },
            { "content", new BsonArray { new BsonDocument { { "type", "text" }, { "text", message.Text } } } },
            { "interaction_id", "ba614450-6fad-4ef8-9253-b966508faa7d" }, { "sequence", sequence }
        };
    }

    private static IReadOnlyList<BsonDocument> PreparedMessageResult(MongoCall call, BsonDocument[] messages)
    {
        int[] fixtureOrder = [3, 1, 4, 2];
        var rows = fixtureOrder.Where(i => i <= messages.Length).Select(i => messages[i - 1]).ToArray();
        IOrderedEnumerable<BsonDocument>? sorted = null;
        if (call.Sort is not null)
        {
            foreach (var key in call.Sort)
            {
                BsonValue Value(BsonDocument row) => MongoDocumentFilter.Field(row, key.Name) ?? BsonNull.Value;
                sorted = (sorted, key.Value.ToInt32()) switch
                {
                    (null, 1) => rows.OrderBy(Value),
                    (null, -1) => rows.OrderByDescending(Value),
                    (_, 1) => sorted!.ThenBy(Value),
                    (_, -1) => sorted!.ThenByDescending(Value),
                    _ => throw new NotSupportedException($"Unexpected sort direction: {key}")
                };
            }
        }
        if (sorted is not null) rows = sorted.ToArray();
        int maximum = call.Limit.GetValueOrDefault();
        return rows.Where(d => MongoDocumentFilter.Matches(call.Filter!, d)).Skip(call.Skip ?? 0)
            .Take(maximum == 0 ? rows.Length : Math.Abs(maximum)).ToArray();
    }

    private static void AssertHttpMessage(JsonElement actual, Message expected)
    {
        Assert.False(actual.TryGetProperty("role", out _));
        Assert.Equal(expected.Id, actual.GetProperty("id").GetString());
        var speaker = actual.GetProperty("speaker");
        Assert.Equal(expected.SpeakerType, speaker.GetProperty("type").GetString());
        Assert.Equal(expected.SpeakerId, speaker.GetProperty("id").GetString());
        var part = Assert.Single(actual.GetProperty("content").EnumerateArray().ToArray());
        Assert.Equal("text", part.GetProperty("type").GetString());
        Assert.Equal(expected.Text, part.GetProperty("text").GetString());
    }

    private static void AssertRecordedTurn(MongoCall[] calls, string database, HistoryTarget target, string interactionId,
        int n, Message input, Message answer)
    {
        var commit = Assert.Single(calls, c => c.Kind == "Commit");
        Assert.NotNull(commit.Transaction);
        var writes = calls.Where(c => c.Kind != "Commit").ToArray();
        Assert.Contains(writes, c => c.Kind == "Find" && target.SelectsConversation(c.Filter));
        Assert.All(writes, c =>
        {
            AssertCollection(c, database);
            Assert.Contains(c.Kind, new[] { "Find", "Insert", "Update", "Replace" });
            if (c.Kind != "Find")
                Assert.Equal(commit.Transaction, c.Transaction);
        });

        var update = Assert.Single(writes, c => c.Kind is "Update" or "Replace");
        if (!target.SelectsConversation(update.Filter))
            Assert.Fail(target.DescribeUpdateFilter(update.Filter));
        Assert.Equal(n + 2, UpdatedLastSequence(update, n));
        if (update.Kind == "Replace")
        {
            var replacement = Assert.Single(update.Documents);
            Assert.Equal(target.Id, replacement["conversation"]["id"].AsString);
            Assert.Equal("conversation", replacement["type"].AsString);
            if (replacement.TryGetValue("_id", out var key))
                Assert.Equal(target.Conversation["_id"], key);
        }
        else
        {
            foreach (var operation in update.Update!)
            foreach (var change in operation.Value.AsBsonDocument)
            {
                static bool AffectsIdentity(string path) =>
                    path is "_id" or "type" or "conversation" or "conversation.id" ||
                    path.StartsWith("conversation.id.", StringComparison.Ordinal) ||
                    path.StartsWith("_id.", StringComparison.Ordinal) || path.StartsWith("type.", StringComparison.Ordinal);
                if (operation.Name == "$rename")
                    Assert.False(AffectsIdentity(change.Value.AsString));
                if (!AffectsIdentity(change.Name) || operation.Name == "$setOnInsert") continue;
                Assert.Equal("$set", operation.Name);
                if (change.Name == "conversation")
                    Assert.Equal(target.Id, change.Value["id"].AsString);
                else
                {
                    var expected = MongoDocumentFilter.Field(target.Conversation, change.Name);
                    Assert.NotNull(expected);
                    Assert.Equal(expected, change.Value);
                }
            }
        }

        var documents = writes.Where(c => c.Kind == "Insert").SelectMany(c => c.Documents).ToArray();
        Assert.Equal(2, documents.Length);
        foreach (var (sequence, message) in new[] { (n + 1, input), (n + 2, answer) })
        {
            var doc = Assert.Single(documents, d => IntegerValue(d["sequence"]) == sequence);
            Assert.Equal("message", doc["type"].AsString);
            Assert.Equal(target.Id, doc["conversation"]["id"].AsString);
            Assert.Equal(interactionId, doc["interaction_id"].AsString);
            Assert.Equal(message.Id, doc["message"]["id"].AsString);
            Assert.Equal(message.SpeakerType, doc["speaker"]["type"].AsString);
            Assert.Equal(message.SpeakerId, doc["speaker"]["id"].AsString);
            var content = Assert.Single(doc["content"].AsBsonArray);
            Assert.Equal("text", content["type"].AsString);
            Assert.Equal(message.Text, content["text"].AsString);
        }
    }

    private static long UpdatedLastSequence(MongoCall call, int n)
    {
        if (call.Kind == "Replace")
            return IntegerValue(Assert.Single(call.Documents)["last_sequence"]);
        var change = call.Update ?? throw new InvalidOperationException("Missing sequence update document.");
        if (change.TryGetValue("$inc", out var increment) && increment.AsBsonDocument.TryGetValue("last_sequence", out var delta))
            return n + IntegerValue(delta);
        if (change.TryGetValue("$set", out var assignments) && assignments.AsBsonDocument.TryGetValue("last_sequence", out var value))
            return IntegerValue(value);
        if (change.Names.All(name => name is "$set" or "$inc" or "$setOnInsert")) return n;
        throw new NotSupportedException($"The test cannot interpret the sequence update: {change}");
    }

    private static void AssertCollection(MongoCall call, string database)
    {
        Assert.Equal(database, call.Database);
        Assert.Equal("conversations", call.Collection);
    }

    private static long IntegerValue(BsonValue value) => value.BsonType switch
    {
        BsonType.Int32 => value.AsInt32,
        BsonType.Int64 => value.AsInt64,
        _ => throw new InvalidOperationException($"Expected a BSON integer, received {value}.")
    };

    private sealed class HistoryTarget(string id, ConversationScopeInput scope, int n, string caseId)
    {
        public string Id => id;
        public BsonDocument Conversation { get; } = ConversationDocument(id, scope, n);
        private readonly BsonDocument route = scope.Route($"{caseId}:B");
        private readonly BsonDocument otherConversation = ConversationDocument(
            id.EndsWith(":A", StringComparison.Ordinal) ? $"{caseId}:B" : $"{caseId}:A", scope, n);
        private readonly BsonDocument[] messages = Enumerable.Range(1, 4).Select(i =>
            PreparedMessageDocument(id, scope, caseId, i)).ToArray();

        private IEnumerable<BsonDocument> OtherMessages()
        {
            foreach (var message in messages)
            {
                var other = message.DeepClone().AsBsonDocument;
                other["conversation"] = otherConversation["conversation"];
                yield return other;
            }
        }

        public IReadOnlyList<BsonDocument> ReadConversation(MongoCall call)
        {
            Assert.Equal(0, call.Skip.GetValueOrDefault());
            return [Conversation];
        }

        public bool SelectsConversation(BsonDocument? filter) =>
            filter is not null && MongoDocumentFilter.Matches(filter, Conversation)
            && !MongoDocumentFilter.Matches(filter, otherConversation) && !MongoDocumentFilter.Matches(filter, route)
            && !messages.Concat(OtherMessages()).Any(d => MongoDocumentFilter.Matches(filter, d));

        public string DescribeUpdateFilter(BsonDocument? filter)
        {
            if (filter is null) return "Unexpected update target: filter is missing.";
            var settings = new MongoDB.Bson.IO.JsonWriterSettings
            {
                OutputMode = MongoDB.Bson.IO.JsonOutputMode.CanonicalExtendedJson
            };
            var lines = new List<string>
            {
                $"Unexpected update target: {filter.ToJson(settings)}",
                $"Target conversation: {Conversation.ToJson(settings)}"
            };
            lines.Add($"Target conversation match: {MongoDocumentFilter.Matches(filter, Conversation)} (expected true)");
            lines.Add($"Other conversation match: {MongoDocumentFilter.Matches(filter, otherConversation)} (expected false)");
            lines.Add($"Current route match: {MongoDocumentFilter.Matches(filter, route)} (expected false)");
            lines.Add($"Target messages match: {messages.Any(d => MongoDocumentFilter.Matches(filter, d))} (expected false)");
            lines.Add($"Other messages match: {OtherMessages().Any(d => MongoDocumentFilter.Matches(filter, d))} (expected false)");
            return string.Join(Environment.NewLine, lines);
        }

        public bool SelectsMessages(BsonDocument? filter)
        {
            if (filter is null || MongoDocumentFilter.Matches(filter, Conversation)
                || MongoDocumentFilter.Matches(filter, route) || MongoDocumentFilter.Matches(filter, otherConversation))
                return false;
            if (messages.Any(d => MongoDocumentFilter.Matches(filter, d)))
                return !OtherMessages().Any(d => MongoDocumentFilter.Matches(filter, d));
            if (n != 0) return false;

            // No message is available to witness an empty range. Check the named scope
            // even when a sequence bound or an empty list of message IDs excludes all rows.
            bool InScope(BsonDocument document) => MongoDocumentFilter.InEmptyQueryScope(filter, document);
            return messages.Any(InScope) && !OtherMessages().Any(InScope)
                && !InScope(Conversation) && !InScope(route) && !InScope(otherConversation);
        }
    }
}
