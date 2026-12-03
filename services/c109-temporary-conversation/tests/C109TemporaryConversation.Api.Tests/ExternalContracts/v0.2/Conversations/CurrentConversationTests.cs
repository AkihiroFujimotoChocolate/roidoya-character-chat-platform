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

        var issuedIds = new HashSet<string>(StringComparer.Ordinal);
        for (var attempt = 0; attempt < starts; attempt++)
        {
            var offset = host.Probe.Calls.Count;
            var gate = host.Probe.ArmCommit(failCommit);
            var reply = await host.PostAsync("start-new-conversation", scope.Request, gate);
            var calls = host.Probe.Calls.Skip(offset).ToArray();
            var newId = AssertNewConversationWrites(host.DatabaseName, scope, calls);
            Assert.True(issuedIds.Add(newId), $"Repeated conversation ID: {newId}");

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

    private static string AssertNewConversationWrites(string database, ConversationScopeInput scope, MongoCall[] calls)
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
        AssertRouteFilter(route.Filter!, scope);
        Assert.True(route.Upsert, "The request must also create the current route when it is absent.");

        // The ID must change even when the target route already exists.
        var changedFields = route.Kind == "Replace"
            ? Assert.Single(route.Documents)
            : route.Update!["$set"].AsBsonDocument;
        Assert.Equal(id, MongoDocumentFilter.Field(changedFields, "conversation.id")?.AsString);
        return id;
    }

    private static void AssertRouteFilter(BsonDocument filter, ConversationScopeInput scope)
    {
        const string priorId = "conversation:previous";
        Assert.True(MongoDocumentFilter.Matches(filter, scope.Route(priorId)), $"Expected current route excluded by {filter}.");
        foreach (var other in scope.OneFieldChanged())
            Assert.False(MongoDocumentFilter.Matches(filter, other.Route(priorId)), $"Filter {filter} includes a different route: {other.RouteKey}.");

        var message = scope.Route(priorId);
        message["_id"] = "message:previous";
        message["type"] = "message";
        message["message"] = new BsonDocument("id", "previous");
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
