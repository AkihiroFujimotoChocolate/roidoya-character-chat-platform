// SPDX-License-Identifier: MIT
// Temporary implementation for the Comic Market 109 (C109) exhibition. This service and the tests that verify its external behavior are planned to be deleted and rewritten in the next development phase.
using System.Reflection;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.IO;
using MongoDB.Driver;

namespace C109TemporaryConversation.Api.Tests.Support;

internal sealed class RecordingCollection<T>(MongoProbe probe, IMongoDatabase database, string db, string collection)
{
    private readonly RenderArgs<T> render = new(BsonSerializer.LookupSerializer<T>(), BsonSerializer.SerializerRegistry);

    public IMongoCollection<T> Create() => MongoSdkProxy.For<IMongoCollection<T>>(Dispatch);

    private object? Dispatch(MethodInfo method, object?[] args)
    {
        var session = args.FirstOrDefault() as IClientSessionHandle;
        int first = session is null ? 0 : 1;
        int? transaction = probe.Transaction(session);
        MongoCall Call(string kind) => new(kind, db, collection, transaction);
        BsonDocument Filter() => ((FilterDefinition<T>)args[first]!).Render(render);
        switch (method.Name)
        {
            case "get_DocumentSerializer": return render.DocumentSerializer;
            case "get_Settings": return new MongoCollectionSettings();
            case "get_Database": return database;
            case "get_CollectionNamespace": return new CollectionNamespace(db, collection);
            case "FindAsync":
                return MongoSdkProxy.Generic(this, nameof(FindAsync), method.GetGenericArguments(),
                    Call("Find") with { Filter = Filter() }, args[first + 1]);
            case "InsertOneAsync":
                probe.Record(Call("Insert") with { Written = [Document((T)args[first]!)] });
                probe.RecordResult($"{method.Name} completed successfully.");
                return Task.CompletedTask;
            case "InsertManyAsync":
                probe.Record(Call("Insert") with { Written = ((IEnumerable<T>)args[first]!).Select(Document).ToArray() });
                probe.RecordResult($"{method.Name} completed successfully.");
                return Task.CompletedTask;
            case "UpdateOneAsync":
                var options = args[first + 2] as UpdateOptions;
                probe.Record(Call("Update") with { Filter = Filter(), Update = RenderUpdate((UpdateDefinition<T>)args[first + 1]!),
                    Upsert = options?.IsUpsert ?? false });
                probe.RecordResult("Update acknowledged; matched=1, modified=1.");
                return Task.FromResult<UpdateResult>(new UpdateResult.Acknowledged(1, 1, null));
            case "ReplaceOneAsync":
                bool upsert = args[first + 2] is ReplaceOptions replace && replace.IsUpsert
                    || args[first + 2] is UpdateOptions update && update.IsUpsert;
                probe.Record(Call("Replace") with { Filter = Filter(), Written = [Document((T)args[first + 1]!)], Upsert = upsert });
                probe.RecordResult("Replacement acknowledged; matched=1, modified=1.");
                return Task.FromResult<ReplaceOneResult>(new ReplaceOneResult.Acknowledged(1, 1, null));
            case "BulkWriteAsync":
                return BulkWrite((IEnumerable<WriteModel<T>>)args[first]!, transaction);
            case "DeleteOneAsync":
            case "DeleteManyAsync":
                probe.Record(Call("Delete") with { Filter = Filter() });
                var deletion = new DeleteResult.Acknowledged(1);
                probe.RecordResult($"{method.Name} acknowledged; deleted={deletion.DeletedCount}.");
                return Task.FromResult<DeleteResult>(deletion);
            default: throw MongoSdkProxy.Unsupported(method);
        }
    }

    private Task<IAsyncCursor<TProjection>> FindAsync<TProjection>(MongoCall call, FindOptions<T, TProjection>? options)
    {
        var projection = options?.Projection?.Render(render with { RenderForFind = true });
        call = call with { Sort = options?.Sort?.Render(render), Limit = options?.Limit,
            Skip = options?.Skip, Projection = projection?.Document };
        var gate = probe.Record(call);
        var prepared = probe.Read(call);
        var documents = prepared.Select(d => Project(d, projection?.Document)).ToArray();
        probe.RecordResult($"Find {db}.{collection}, SDK result: {new BsonArray(documents)}");
        var serializer = projection?.ProjectionSerializer ?? BsonSerializer.LookupSerializer<TProjection>();
        var batch = documents.Select(d =>
        {
            using var reader = new BsonDocumentReader(d);
            return serializer.Deserialize(BsonDeserializationContext.CreateRoot(reader));
        }).ToArray();
        IAsyncCursor<TProjection> cursor = new PreparedCursor<TProjection>(batch);
        var result = gate is null ? Task.FromResult(cursor) : gate.Bind(cursor);
        probe.ObserveReadTask?.Invoke(call, result);
        return result;
    }

    // Apply the public find projection before decoding the prepared BSON. Refuse
    // unsupported computed expressions rather than silently returning extra fields.
    private static BsonDocument Project(BsonDocument source, BsonDocument? projection)
    {
        if (projection is null || projection.ElementCount == 0) return source;
        bool Included(BsonValue value) => value switch
        {
            BsonBoolean b => b.Value,
            BsonInt32 i when i.Value is 0 or 1 => i.Value == 1,
            _ => throw new NotSupportedException($"The SDK fixture cannot supply computed projection {projection}.")
        };
        var include = projection.Where(e => e.Name != "_id").Any(e => Included(e.Value))
            || projection.ElementCount == 1 && projection.Contains("_id") && Included(projection["_id"]);
        var paths = projection.Where(e => Included(e.Value) == include).Select(e => e.Name).ToHashSet();
        if (include && !projection.Contains("_id")) paths.Add("_id");

        BsonValue Select(BsonValue value, string prefix)
        {
            if (value is BsonArray array) return new BsonArray(array.Select(v => Select(v, prefix)));
            if (value is not BsonDocument doc) return value;
            var result = new BsonDocument();
            foreach (var field in doc)
            {
                var path = prefix + field.Name;
                if (paths.Contains(path)) { if (include) result.Add(field); }
                else if (paths.Any(p => p.StartsWith(path + ".", StringComparison.Ordinal)))
                    result.Add(field.Name, Select(field.Value, path + "."));
                else if (!include) result.Add(field);
            }
            return result;
        }
        return Select(source, "").AsBsonDocument;
    }

    private BsonDocument RenderUpdate(UpdateDefinition<T> update) =>
        update.Render(render) is BsonDocument document ? document
            : throw new NotSupportedException("This SDK test double supports update documents; it cannot interpret pipeline updates.");

    private static BsonDocument Document(T value) => value.ToBsonDocument(typeof(T));

    private Task<BulkWriteResult<T>> BulkWrite(IEnumerable<WriteModel<T>> writes, int? transaction)
    {
        var models = writes.ToArray();
        int inserted = 0, updated = 0, deleted = 0;
        foreach (var model in models)
        {
            MongoCall call = new("", db, collection, transaction);
            switch (model)
            {
                case InsertOneModel<T> insert:
                    probe.Record(call with { Kind = "Insert", Written = [Document(insert.Document)] });
                    inserted++;
                    break;
                case UpdateOneModel<T> update:
                    probe.Record(call with { Kind = "Update", Filter = update.Filter.Render(render),
                        Update = RenderUpdate(update.Update), Upsert = update.IsUpsert });
                    updated++;
                    break;
                case ReplaceOneModel<T> replace:
                    probe.Record(call with { Kind = "Replace", Filter = replace.Filter.Render(render),
                        Written = [Document(replace.Replacement)], Upsert = replace.IsUpsert });
                    updated++;
                    break;
                case DeleteOneModel<T> remove:
                    probe.Record(call with { Kind = "Delete", Filter = remove.Filter.Render(render) });
                    deleted++;
                    break;
                case DeleteManyModel<T> removeMany:
                    probe.Record(call with { Kind = "Delete", Filter = removeMany.Filter.Render(render) });
                    deleted++;
                    break;
                default: throw new NotSupportedException($"Unconfigured SDK write {model.GetType().Name}.");
            }
        }
        probe.RecordResult($"Bulk write acknowledged; inserted={inserted}, matched={updated}, modified={updated}, deleted={deleted}.");
        return Task.FromResult<BulkWriteResult<T>>(new BulkWriteResult<T>.Acknowledged(
            models.Length, updated, deleted, inserted, updated, models, []));
    }

    private sealed class PreparedCursor<TItem>(IReadOnlyList<TItem> batch) : IAsyncCursor<TItem>
    {
        private bool started;
        public IEnumerable<TItem> Current { get; private set; } = [];
        public bool MoveNext(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Current = started ? [] : batch;
            started = true;
            return Current.Any();
        }
        public Task<bool> MoveNextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(MoveNext(cancellationToken));
        public void Dispose() { }
    }
}
