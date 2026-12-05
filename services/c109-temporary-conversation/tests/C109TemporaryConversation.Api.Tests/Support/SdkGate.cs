// SPDX-License-Identifier: MIT
// Temporary implementation for the Comic Market 109 (C109) exhibition. This service and the tests that verify its external behavior are planned to be deleted and rewritten in the next development phase.
namespace C109TemporaryConversation.Api.Tests.Support;

internal sealed class SdkGate(bool fail)
{
    private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object sync = new();
    private Task resultTask = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task;
    private Action? release;
    private Action? cancel;
    private bool cancelled;

    public Task Reached => reached.Task;
    public Exception Failure { get; } = new InvalidOperationException("Commit failed at the test SDK boundary.");

    // Capture the state of the actual task returned to the application.
    public Task ResultTask { get { lock (sync) return resultTask; } }

    internal Task<T> Bind<T>(T result)
    {
        lock (sync)
        {
            var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            resultTask = source.Task;
            release = () =>
            {
                if (fail) source.TrySetException(Failure);
                else source.TrySetResult(result);
            };
            cancel = () => source.TrySetCanceled();
            if (cancelled) cancel();
            reached.TrySetResult();
            return source.Task;
        }
    }

    public void Release()
    {
        lock (sync)
        {
            if (release is null) throw new InvalidOperationException("The SDK call has not been reached.");
            release();
        }
    }

    public void Cancel()
    {
        lock (sync)
        {
            cancelled = true;
            cancel?.Invoke();
        }
    }
}
