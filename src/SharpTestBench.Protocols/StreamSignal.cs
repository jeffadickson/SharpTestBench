namespace SharpTestBench.Protocols;

/// <summary>
/// Broadcast a state change on the simulator thread. Detach the old generation
/// before running inline continuations, which may immediately wait again.
/// Task.WaitAsync removes a canceled subscriber without canceling its peers.
/// </summary>
internal sealed class StreamSignal
{
    TaskCompletionSource? pending;

    internal Task WaitAsync(CancellationToken ct) => (pending ??= new()).Task.WaitAsync(ct);

    internal void Pulse()
    {
        var previous = pending;
        pending = null;
        previous?.TrySetResult();
    }

    internal void Cancel()
    {
        var previous = pending;
        pending = null;
        previous?.TrySetCanceled();
    }
}
