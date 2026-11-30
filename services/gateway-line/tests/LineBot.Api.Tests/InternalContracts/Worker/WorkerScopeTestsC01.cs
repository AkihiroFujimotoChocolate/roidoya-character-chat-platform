#if PHASE2_GATEWAY_TESTS
// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using LineBot.Api.Chat;
using LineBot.Api.Processing;
using LineBot.Api.Queueing;
using LineBot.Api.Tests.InternalContracts.Support.V01;
using LineBot.Api.Tests.InternalContracts.Support;
using LineBot.Api.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using Request = LineBot.Api.Contracts.V0_1.ChatServiceRequest;

namespace LineBot.Api.Tests.InternalContracts.Worker;

public sealed class WorkerScopeTestsC01(ITestOutputHelper output) : DiagnosticTest(output)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Fact(DisplayName = "C01-Internal-16-02: Resolver failure is logged and the next event still replies")]
    [Trait("Case", "C01-Internal-16")]
    public async Task Worker_ResolverThrows_DisposesScopeAndContinues()
    {
        var first = Phase2FlowSamples.Random("0.1");
        var second = Phase2FlowSamples.Random("0.1");
        var secondContext = await second.PrepareReplyContextAsync();
        var failure = new InvalidOperationException("resolver-failed-test");
        var reply = new ReplyBoundaryDouble();
        var disposed = new ConcurrentQueue<Guid>();
        var firstScope = Guid.Empty;
        var secondScope = Guid.Empty;
        var processed = new List<string>();
        await using var rig = new Phase2WorkerRig(services =>
        {
            services.AddScoped(_ => new ScopeMarker(disposed));
            services.AddScoped<IContractServicesResolver>(provider =>
            {
                var scope = provider.GetRequiredService<ScopeMarker>();
                return new ResolverDouble((job, _) =>
                {
                    if (Phase2FlowSamples.EventId(job) == first.EventId)
                    {
                        firstScope = scope.Id;
                        return Task.FromException<IContractServices>(failure);
                    }
                    secondScope = scope.Id;
                    return Task.FromResult<IContractServices>(new ContractServicesDouble((item, _) =>
                    {
                        processed.Add(Phase2FlowSamples.EventId(item));
                        return Task.FromResult(new ContractProcessingResult(PreparationOutcome.Ready,
                            new() { Status = "ok", Messages = [second.ReplyText] }, secondContext, null));
                    }));
                });
            });
            services.AddScoped<ILineReplyService>(_ => reply);
        });
        Trace("C01-Internal-16-02", new { first, second, Error = failure.Message, WaitSeconds = 10 });
        await rig.StartAsync().WaitAsync(Limit);
        var firstLog = rig.Logs.Entries.Count;
        await rig.Queue.DeliverAsync(first.Job(), CancellationToken.None).WaitAsync(Limit);
        var logs = rig.Logs.Entries.Skip(firstLog).ToArray();
        Trace("C01-Internal-16-02-observed", new { first.EventId, Logs = logs.Select(entry => new { entry.Category, entry.Level, entry.Message, entry.Values, Exception = entry.Exception?.ToString() }) });
        Assert.Contains(logs, entry => ReferenceEquals(failure, entry.Exception)
            || entry.Exception?.Message.Contains(failure.Message, StringComparison.Ordinal) == true
            || entry.Message.Contains(failure.Message, StringComparison.Ordinal)
            || entry.Values.Values.Any(value => value?.ToString()?.Contains(failure.Message, StringComparison.Ordinal) == true));
        Assert.Empty(reply.Calls);
        Assert.Equal(firstScope, Assert.Single(disposed));
        await rig.Queue.DeliverAsync(second.Job(), CancellationToken.None).WaitAsync(Limit);
        Assert.Equal(second.EventId, Assert.Single(processed));
        Assert.Equal(second.EventId, Assert.Single(reply.Calls).Context.WebhookEventId);
        Assert.NotEqual(firstScope, secondScope);
        Assert.Equal(new[] { firstScope, secondScope }, disposed.ToArray());
    }

    private sealed class ScopeMarker(ConcurrentQueue<Guid> disposed) : IDisposable
    {
        internal Guid Id { get; } = Guid.NewGuid();
        public void Dispose() => disposed.Enqueue(Id);
    }
}
#endif
