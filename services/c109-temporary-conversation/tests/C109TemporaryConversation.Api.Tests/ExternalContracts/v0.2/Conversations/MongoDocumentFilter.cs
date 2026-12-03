// SPDX-License-Identifier: MIT
// Temporary implementation for the Comic Market 109 (C109) exhibition. This service and the tests that verify its external behavior are planned to be deleted and rewritten in the next development phase.
using C109TemporaryConversation.Api.Tests.Support;
using MongoDB.Bson;

namespace C109TemporaryConversation.Api.Tests.ExternalContracts.V0_2.Conversations;

// Compare SDK selectors with individual documents prepared by the test.
internal static class MongoDocumentFilter
{
    // A zero limit means unlimited. Every nonzero limit admits a single result.
    internal static IReadOnlyList<BsonDocument> PreparedSingle(MongoCall call, BsonDocument document) =>
        call.Skip.GetValueOrDefault() == 0 && call.Filter is not null && Matches(call.Filter, document)
            ? [document] : [];

    internal static bool Matches(BsonDocument filter, BsonDocument document) => filter.Elements.All(element =>
        element.Name switch
        {
            "$and" => element.Value.AsBsonArray.All(term => Matches(term.AsBsonDocument, document)),
            "$or" => element.Value.AsBsonArray.Any(term => Matches(term.AsBsonDocument, document)),
            _ => MatchesValue(Field(document, element.Name), element.Value)
        });

    private static bool MatchesValue(BsonValue? value, BsonValue expression)
    {
        if (expression is BsonDocument operators && operators.ElementCount > 0 &&
            operators.GetElement(0).Name.StartsWith('$'))
            return operators.Elements.All(op => op.Name switch
            {
                "$eq" => op.Value.Equals(value),
                "$in" => op.Value.AsBsonArray.Any(v => v.Equals(value)),
                "$gt" => value is not null && value.CompareTo(op.Value) > 0,
                "$gte" => value is not null && value.CompareTo(op.Value) >= 0,
                "$lt" => value is not null && value.CompareTo(op.Value) < 0,
                "$lte" => value is not null && value.CompareTo(op.Value) <= 0,
                _ => throw new NotSupportedException($"Unsupported SDK selector: {op.Name}")
            });
        return expression.Equals(value);
    }

    internal static BsonValue? Field(BsonDocument document, string path)
    {
        if (document.TryGetValue(path, out var literal)) return literal;
        BsonValue value = document;
        foreach (var name in path.Split('.'))
        {
            if (value is not BsonDocument nested || !nested.TryGetValue(name, out var next)) return null;
            value = next;
        }
        return value;
    }
}
