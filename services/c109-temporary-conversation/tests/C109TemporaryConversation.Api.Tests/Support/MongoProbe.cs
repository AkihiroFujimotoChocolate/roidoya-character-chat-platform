// SPDX-License-Identifier: MIT
// Temporary implementation for the Comic Market 109 (C109) exhibition. This service and the tests that verify its external behavior are planned to be deleted and rewritten in the next development phase.
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace C109TemporaryConversation.Api.Tests.Support;

internal sealed record MongoCall(string Kind, string Database, string Collection, int? Transaction,
    BsonDocument? Filter = null, BsonDocument? Sort = null, int? Limit = null, BsonDocument? Update = null,
    IReadOnlyList<BsonDocument>? Written = null, bool Upsert = false)
{
    public IReadOnlyList<BsonDocument> Documents => Written ?? [];
    public int? Skip { get; init; }
    public BsonDocument? Projection { get; init; }
}

// DispatchProxy permits the service to use its own document types. Render filters,
// updates and values with the driver's serializer for the selected collection.
public class MongoSdkProxy : DispatchProxy
{
    private Func<MethodInfo, object?[], object?> dispatch = null!;

    internal static T For<T>(Func<MethodInfo, object?[], object?> dispatch) where T : class
    {
        T value = Create<T, MongoSdkProxy>();
        ((MongoSdkProxy)(object)value).dispatch = dispatch;
        return value;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args) => dispatch(method!, args ?? []);

    internal static object? Generic(object target, string name, Type[] types, params object?[] args)
    {
        MethodInfo method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        try { return method.MakeGenericMethod(types).Invoke(target, args); }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }

    internal static Exception Unsupported(MethodInfo method) =>
        new NotSupportedException($"The test SDK does not implement {method.DeclaringType?.Name}.{method.Name}.");
}

internal sealed class MongoProbe
{
    private readonly ConcurrentQueue<MongoCall> calls = new();
    private readonly ConcurrentQueue<string> results = new();
    public IReadOnlyList<string> Diagnostics => results.ToArray();
    internal void RecordResult(string result) => results.Enqueue(result);
    private readonly ConcurrentDictionary<IClientSessionHandle, int> transactions =
        new(ReferenceEqualityComparer.Instance);
    private int nextTransaction;
    private readonly object gateLock = new();
    private (Func<MongoCall, bool> Match, SdkGate Gate)? pending;

    public MongoProbe() => Client = MongoSdkProxy.For<IMongoClient>(ClientCall);
    public IMongoClient Client { get; }
    public IReadOnlyList<MongoCall> Calls => calls.ToArray();
    public Func<MongoCall, IReadOnlyList<BsonDocument>> Read { get; set; } =
        call => throw new InvalidOperationException($"No result was prepared for {call}.");

    internal Action<MongoCall, Task>? ObserveReadTask { get; set; }

    public SdkGate ArmRead(Func<MongoCall, bool> predicate) =>
        Arm(c => c.Kind == "Find" && predicate(c), false);

    public SdkGate ArmCommit(bool fail = false) => Arm(c => c.Kind == "Commit", fail);

    private SdkGate Arm(Func<MongoCall, bool> predicate, bool fail)
    {
        lock (gateLock)
        {
            if (pending is not null) throw new InvalidOperationException("An SDK gate is already armed.");
            var gate = new SdkGate(fail);
            pending = (predicate, gate);
            return gate;
        }
    }

    internal SdkGate? Record(MongoCall call)
    {
        calls.Enqueue(call);
        lock (gateLock)
        {
            if (pending is not { } item || !item.Match(call)) return null;
            pending = null;
            return item.Gate;
        }
    }

    internal int? Transaction(IClientSessionHandle? session) =>
        session is not null && transactions.TryGetValue(session, out int id) ? id : null;

    private object? ClientCall(MethodInfo method, object?[] args) => method.Name switch
    {
        "GetDatabase" => MakeDatabase((string)args[0]!),
        "StartSession" => MakeSession(),
        "StartSessionAsync" => Task.FromResult(MakeSession()),
        "get_Settings" => new MongoClientSettings(),
        "Dispose" => null,
        _ => throw MongoSdkProxy.Unsupported(method)
    };

    private IMongoDatabase MakeDatabase(string name)
    {
        IMongoDatabase? database = null;
        database = MongoSdkProxy.For<IMongoDatabase>((method, args) => method.Name switch
        {
            "GetCollection" => MongoSdkProxy.Generic(this, nameof(MakeCollection),
                method.GetGenericArguments(), database, name, args[0]),
            "get_DatabaseNamespace" => new DatabaseNamespace(name),
            "get_Settings" => new MongoDatabaseSettings(),
            "get_Client" => Client,
            _ => throw MongoSdkProxy.Unsupported(method)
        });
        return database;
    }

    private IMongoCollection<T> MakeCollection<T>(IMongoDatabase database, string db, string collection) =>
        new RecordingCollection<T>(this, database, db, collection).Create();

    private IClientSessionHandle MakeSession()
    {
        IClientSessionHandle? session = null;
        session = MongoSdkProxy.For<IClientSessionHandle>((method, args) =>
        {
            switch (method.Name)
            {
                case "StartTransaction":
                    if (!transactions.TryAdd(session!, Interlocked.Increment(ref nextTransaction)))
                        throw new InvalidOperationException("Transaction already active.");
                    return null;
                case "CommitTransactionAsync":
                    if (!transactions.TryRemove(session!, out int tx))
                        throw new InvalidOperationException("Commit outside a transaction.");
                    var gate = Record(new MongoCall("Commit", "", "", tx));
                    return gate is null ? Task.CompletedTask : gate.Bind(true);
                case "WithTransactionAsync":
                    return MongoSdkProxy.Generic(this, nameof(RunTransactionAsync), method.GetGenericArguments(),
                        session, args[0], args[1], args[2]);
                case "AbortTransactionAsync":
                    transactions.TryRemove(session!, out _);
                    return Task.CompletedTask;
                case "AbortTransaction":
                case "Dispose":
                    transactions.TryRemove(session!, out _);
                    return null;
                case "get_IsInTransaction": return transactions.ContainsKey(session!);
                case "get_Client": return Client;
                default: throw MongoSdkProxy.Unsupported(method);
            }
        });
        return session;
    }

    private async Task<TResult> RunTransactionAsync<TResult>(IClientSessionHandle session,
        Func<IClientSessionHandle, CancellationToken, Task<TResult>> callback,
        TransactionOptions? options, CancellationToken token)
    {
        session.StartTransaction(options);
        try
        {
            TResult result = await callback(session, token);
            await session.CommitTransactionAsync(token);
            return result;
        }
        finally { transactions.TryRemove(session, out _); }
    }
}
