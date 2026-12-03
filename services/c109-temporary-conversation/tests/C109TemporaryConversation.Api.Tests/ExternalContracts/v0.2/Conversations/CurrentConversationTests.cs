// SPDX-License-Identifier: MIT
// Temporary implementation for the Comic Market 109 (C109) exhibition. This service and the tests that verify its external behavior are planned to be deleted and rewritten in the next development phase.
using System.Text.Json;
using C109TemporaryConversation.Api.Tests.Support;
using MongoDB.Bson;
using Xunit;
using Xunit.Abstractions;

namespace C109TemporaryConversation.Api.Tests.ExternalContracts.V0_2.Conversations;

public sealed class CurrentConversationTests(ITestOutputHelper output)
{
    [Theory(DisplayName = "C02-External-01: Look up the current conversation for the four input fields")]
    [Trait("Case", "C02-External-01")]
    [InlineData("C02-External-01-01", "No current route returns an explicit null ID", "lookup-absent", null)]
    [InlineData("C02-External-01-02", "A current route returns its conversation ID", "lookup-present", "conversation:lookup-present")]
    public async Task GetCurrentConversation_SearchesRequestedScopeAndReturnsSdkResult(
        string caseId, string condition, string input, string? currentId)
    {
        var scope = ConversationScopeInput.From(input);
        await using var host = new CoreTestHost(output, caseId,
            $"{condition}; find route {scope.RouteKey}; SDK returns {currentId ?? "no document"}; HTTP 200 conversation.id = {currentId ?? "null"}.");

        var observedId = await LookupAsync(host, scope, currentId);
        Assert.Equal(currentId, observedId);
    }

    [Theory(DisplayName = "C02-External-02: Start a new conversation and change its current route in one transaction")]
    [Trait("Case", "C02-External-02")]
    [InlineData("C02-External-02-01", "Two successful starts issue distinct IDs for the same scope", "start-twice", 2, false)]
    [InlineData("C02-External-02-02", "A failed commit cannot return HTTP 200", "start-failed", 1, true)]
    public async Task StartNewConversation_CreatesConversationAndSetsRouteThenReportsCommitResult(
        string caseId, string condition, string input, int starts, bool failCommit)
    {
        var scope = ConversationScopeInput.From(input);
        await using var host = new CoreTestHost(output, caseId,
            $"{condition}; insert a new conversation and upsert route {scope.RouteKey} with the same ID in one transaction; " +
            $"writes succeed; commit {(failCommit ? "fails; non-200 or the injected failure" : "succeeds; HTTP 200 with the stored ID")}.");

        BsonDocument? previousConversation = null;
        for (var attempt = 0; attempt < starts; attempt++)
        {
            var offset = host.Probe.Calls.Count;
            var gate = host.Probe.ArmCommit(failCommit);
            var reply = await host.PostAsync("start-new-conversation", scope.Request, gate);
            var calls = host.Probe.Calls.Skip(offset).ToArray();
            var created = AssertNewConversationWrites(host.DatabaseName, scope, calls, previousConversation);
            string newId = created["conversation"]["id"].AsString;
            if (previousConversation is not null)
                Assert.NotEqual(previousConversation["conversation"]["id"].AsString, newId);
            previousConversation = created;

            if (failCommit)
            {
                if (reply.StatusCode.HasValue)
                    Assert.NotEqual(200, reply.StatusCode.Value);
                else
                    Assert.NotNull(reply.Error); // The host verifies the identity of the injected failure.
            }
            else
            {
                Assert.Equal(200, reply.StatusCode);
                var id = reply.Body.GetProperty("conversation").GetProperty("id");
                Assert.Equal(JsonValueKind.String, id.ValueKind);
                Assert.Equal(newId, id.GetString());
            }
        }
    }

    internal static async Task<string> GetPreparedConversationIdAsync(
        CoreTestHost host, ConversationScopeInput scope, string id)
    {
        var result = await LookupAsync(host, scope, id);
        Assert.Equal(id, result);
        return result!;
    }

    private static async Task<string?> LookupAsync(CoreTestHost host, ConversationScopeInput scope, string? id)
    {
        var offset = host.Probe.Calls.Count;
        var prepared = id is null ? null : scope.Route(id);
        host.Probe.Read = call => prepared is null ? [] : MongoDocumentFilter.PreparedSingle(call, prepared);
        var gate = host.Probe.ArmRead(call => call.Kind == "Find");
        var reply = await host.PostAsync("get-current-conversation", scope.Request, gate);
        var reads = host.Probe.Calls.Skip(offset).ToArray();
        Assert.NotEmpty(reads);
        Assert.All(reads, read =>
        {
            Assert.Equal("Find", read.Kind);
            Assert.Equal(host.DatabaseName, read.Database);
            Assert.Equal("conversations", read.Collection);
            AssertRouteFilter(read.Filter!, scope);
            Assert.Equal(0, read.Skip.GetValueOrDefault());
        });

        Assert.Equal(200, reply.StatusCode);
        var observed = reply.Body.GetProperty("conversation").GetProperty("id");
        Assert.Equal(id is null ? JsonValueKind.Null : JsonValueKind.String, observed.ValueKind);
        return observed.GetString();
    }

    private static BsonDocument AssertNewConversationWrites(string database, ConversationScopeInput scope, MongoCall[] calls,
        BsonDocument? previousConversation)
    {
        var commit = Assert.Single(calls, c => c.Kind == "Commit");
        Assert.NotNull(commit.Transaction);
        var writes = calls.Where(c => c.Kind is "Insert" or "Update" or "Replace" or "Delete").ToArray();
        Assert.All(writes, call =>
        {
            Assert.Equal(database, call.Database);
            Assert.Equal("conversations", call.Collection);
            Assert.Equal(commit.Transaction, call.Transaction);
        });

        // Every mutation in this request must either create its new conversation or set its route.
        Assert.Equal(2, writes.Length);
        var insert = Assert.Single(writes, c => c.Kind == "Insert");
        var conversation = Assert.Single(insert.Documents);
        Assert.Equal("conversation", conversation["type"].AsString);
        var id = conversation["conversation"].AsBsonDocument["id"].AsString;
        var route = Assert.Single(writes, c => c.Kind is "Update" or "Replace");
        string priorId = previousConversation is null ? "conversation:previous" : previousConversation["conversation"]["id"].AsString;
        AssertRouteFilter(route.Filter!, scope, priorId);
        if (previousConversation is not null)
            Assert.False(MongoDocumentFilter.Matches(route.Filter!, previousConversation),
                $"Route update also selects the previously created conversation: {previousConversation}");
        Assert.True(route.Upsert, "The request must also create the current route when it is absent.");

        // Check the observable route fields both when inserting and when modifying an existing route.
        foreach (bool inserting in new[] { false, true })
        {
            var oldRoute = scope.Route(priorId);
            BsonValue? Result(string path)
            {
                var initial = inserting ? FilterEquality(route.Filter!, path) : MongoDocumentFilter.Field(oldRoute, path);
                return RouteFieldAfterWrite(route, path, initial, inserting);
            }

            Assert.Equal(id, Result("conversation.id")?.AsString);
            Assert.Equal("conversation_route", Result("type")?.AsString);
            var key = Result("_id");
            if (!inserting) Assert.NotNull(key);
            if (key is not null) Assert.Equal(scope.RouteKey, key.AsBsonDocument);
            // Retain non-scope predicates (including a conditional previous conversation ID) at
            // their original values while testing whether the scope still identifies the route.
            var scopeProbe = scope.Route(priorId);
            if (key is null) scopeProbe.Remove("_id");
            foreach (var (group, field, expected) in new[]
            {
                ("origin", "channel_type", scope.ChannelType), ("origin", "channel_instance_id", scope.ChannelInstanceId),
                ("actor", "id", scope.ActorId), ("character", "id", scope.CharacterId)
            })
            {
                var value = Result(group + "." + field);
                if (key is null) Assert.NotNull(value);
                if (value is null) scopeProbe[group].AsBsonDocument.Remove(field);
                else Assert.Equal(expected, value.AsString);
            }
            Assert.True(MongoDocumentFilter.Matches(route.Filter!, scopeProbe),
                $"Written route no longer matches the requested scope: {route.Filter}");
        }
        return conversation;
    }

    private static BsonValue? FilterEquality(BsonDocument filter, string path)
    {
        foreach (var term in filter)
        {
            if (term.Name == "$and")
            {
                foreach (var child in term.Value.AsBsonArray)
                    if (FilterEquality(child.AsBsonDocument, path) is { } value) return value;
                continue;
            }
            if (term.Name != path && !path.StartsWith(term.Name + ".", StringComparison.Ordinal)) continue;
            BsonValue equality = term.Value;
            if (equality is BsonDocument expression && expression.Names.Any(n => n.StartsWith('$')))
            {
                if (expression.TryGetValue("$eq", out var eq)) equality = eq;
                else if (expression.TryGetValue("$in", out var set) && set.AsBsonArray.Count == 1) equality = set.AsBsonArray[0];
                else continue;
            }
            if (term.Name == path) return equality;
            if (equality is BsonDocument parent)
                return MongoDocumentFilter.Field(parent, path[(term.Name.Length + 1)..]);
        }
        return null;
    }

    private static BsonValue? RouteFieldAfterWrite(MongoCall route, string path, BsonValue? prior, bool inserting)
    {
        if (route.Kind == "Replace")
            return MongoDocumentFilter.Field(Assert.Single(route.Documents), path) ?? (path == "_id" ? prior : null);
        foreach (var operation in route.Update!)
        {
            if (operation.Name == "$setOnInsert" && !inserting) continue;
            foreach (var field in operation.Value.AsBsonDocument)
            {
                if (field.Name != path && !path.StartsWith(field.Name + ".", StringComparison.Ordinal))
                {
                    Assert.False(path == "_id" && field.Name.StartsWith("_id.", StringComparison.Ordinal),
                        "The route key is immutable.");
                    if (operation.Name == "$rename")
                    {
                        string destination = field.Value.AsString;
                        Assert.False(path == destination || path.StartsWith(destination + ".", StringComparison.Ordinal),
                            $"Rename into a route identity field: {destination}");
                    }
                    continue;
                }
                if (operation.Name is "$unset" or "$rename") return null;
                Assert.Contains(operation.Name, new[] { "$set", "$setOnInsert" });
                if (field.Name == path) return field.Value;
                return field.Value is BsonDocument parent ? MongoDocumentFilter.Field(parent, path[(field.Name.Length + 1)..]) : null;
            }
        }
        return prior;
    }

    private static void AssertRouteFilter(BsonDocument filter, ConversationScopeInput scope, string priorId = "conversation:previous")
    {
        Assert.True(MongoDocumentFilter.Matches(filter, scope.Route(priorId)), $"Expected current route excluded by {filter}.");
        foreach (var other in scope.OneFieldChanged())
            Assert.False(MongoDocumentFilter.Matches(filter, other.Route(priorId)), $"Filter {filter} includes a different route: {other.RouteKey}.");

        var message = ConversationHistoryTests.PreparedMessageDocument(priorId, scope, "previous", 1);
        Assert.False(MongoDocumentFilter.Matches(filter, message), $"Filter {filter} includes a previous message.");

        var conversation = scope.Route(priorId);
        conversation["_id"] = "conversation:" + priorId;
        conversation["type"] = "conversation";
        Assert.False(MongoDocumentFilter.Matches(filter, conversation), $"Filter {filter} includes a conversation document.");
    }

}

internal sealed record ConversationScopeInput(string ChannelType, string ChannelInstanceId, string ActorId, string CharacterId)
{
    public static ConversationScopeInput From(string input) =>
        new($"channel-{input}", $"instance-{input}", $"actor-{input}", $"character-{input}");

    public object Request => new
    {
        origin = new { channel_type = ChannelType, channel_instance_id = ChannelInstanceId },
        actor = new { id = ActorId }, character = new { id = CharacterId }
    };

    public BsonDocument RouteKey => new()
    {
        { "channel_type", ChannelType }, { "channel_instance_id", ChannelInstanceId },
        { "actor_id", ActorId }, { "character_id", CharacterId }
    };

    public BsonDocument Route(string id) => new()
    {
        { "_id", RouteKey }, { "id", "8a846a69-e87e-45da-84f8-7239ad21334a" },
        { "type", "conversation_route" }, { "conversation", new BsonDocument("id", id) },
        { "origin", new BsonDocument { { "channel_type", ChannelType }, { "channel_instance_id", ChannelInstanceId } } },
        { "actor", new BsonDocument("id", ActorId) }, { "character", new BsonDocument("id", CharacterId) }
    };

    public IEnumerable<ConversationScopeInput> OneFieldChanged()
    {
        yield return this with { ChannelType = ChannelType + "-other" };
        yield return this with { ChannelInstanceId = ChannelInstanceId + "-other" };
        yield return this with { ActorId = ActorId + "-other" };
        yield return this with { CharacterId = CharacterId + "-other" };
    }
}
