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

    // Only used when no message exists for the requested conversation.
    // Keep scope predicates, but do not require a prepared message to satisfy a data bound.
    internal static bool InEmptyQueryScope(BsonDocument filter, BsonDocument document) =>
        ReadScope(filter, document).Matches;

    private readonly record struct Scope(bool Matches, bool Empty, bool NamesConversation);

    private static Scope ReadScope(BsonDocument filter, BsonDocument document)
    {
        Scope And(IEnumerable<Scope> terms) => terms.Aggregate(new Scope(true, false, false),
            (left, right) => new Scope(left.Matches && right.Matches, left.Empty || right.Empty,
                left.NamesConversation || right.NamesConversation));

        Scope Read(BsonElement element)
        {
            if (element.Name is "$and" or "$or")
            {
                var arms = element.Value.AsBsonArray.Select(term => ReadScope(term.AsBsonDocument, document)).ToArray();
                if (element.Name == "$and") return And(arms);
                // An impossible alternative does not widen another alternative's scope.
                var live = arms.Where(arm => !arm.Empty).ToArray();
                var named = arms.Where(arm => arm.NamesConversation).ToArray();
                var relevant = live.Length > 0 ? live : named.Length > 0 ? named : arms;
                return new Scope(relevant.Any(arm => arm.Matches), live.Length == 0,
                    relevant.Any(arm => arm.NamesConversation));
            }
            bool namesConversation = element.Name is "conversation" or "conversation.id";
            var field = Field(document, element.Name);
            bool matches = namesConversation || element.Name is "type" or "_id"
                ? MatchesValue(field, element.Value) : field is not null;
            bool empty = IsEmptyMessageConstraint(element);
            return new Scope(matches, empty, namesConversation);
        }
        return And(filter.Elements.Select(Read));
    }

    private static bool IsEmptyMessageConstraint(BsonElement term)
    {
        static bool Below(BsonValue value, long bound) =>
            (value.BsonType is BsonType.Int32 or BsonType.Int64) && value.ToInt64() < bound;

        bool sequence = term.Name == "sequence";
        if (term.Value is not BsonDocument bounds) return sequence && Below(term.Value, 1);
        return bounds.Elements.Any(op => op.Name switch
        {
            "$in" => op.Value.AsBsonArray.All(value => sequence && Below(value, 1)),
            "$eq" or "$lte" => sequence && Below(op.Value, 1),
            "$lt" => sequence && Below(op.Value, 2),
            _ => false
        });
    }

    private static bool MatchesValue(BsonValue? value, BsonValue expression)
    {
        if (expression is BsonDocument operators && operators.ElementCount > 0 &&
            operators.GetElement(0).Name.StartsWith('$'))
            return operators.Elements.All(op => op.Name switch
            {
                "$eq" => EqualValues(op.Value, value),
                "$in" => op.Value.AsBsonArray.Any(v => EqualValues(v, value)),
                "$gt" => value is not null && value.CompareTo(op.Value) > 0,
                "$gte" => value is not null && value.CompareTo(op.Value) >= 0,
                "$lt" => value is not null && value.CompareTo(op.Value) < 0,
                "$lte" => value is not null && value.CompareTo(op.Value) <= 0,
                _ => throw new NotSupportedException($"Unsupported SDK selector: {op.Name}")
            });
        return EqualValues(expression, value);
    }

    private static bool EqualValues(BsonValue expected, BsonValue? actual)
    {
        if (actual is { IsNumeric: true } && expected.IsNumeric)
            return actual.CompareTo(expected) == 0;

        return expected.Equals(actual);
    }

    internal static BsonValue? Field(BsonDocument document, string path)
    {
        BsonValue value = document;
        foreach (var name in path.Split('.'))
        {
            if (value is not BsonDocument nested || !nested.TryGetValue(name, out var next)) return null;
            value = next;
        }
        return value;
    }
}
