namespace SharpTestBench;

/// <summary>Owns cleanup callbacks in reverse registration order. Register immediately after acquisition.</summary>
public sealed class CleanupScope
{
    readonly List<Func<CancellationToken, Task>> callbacks = new();
    readonly Action checkAccess;
    Task? completion;
    bool closing;

    internal bool HasEntries => callbacks.Count != 0;

    /// <summary>Initializes a new standalone cleanup scope.</summary>
    public CleanupScope() : this(() => { }) { }
    internal CleanupScope(Action checkAccess) => this.checkAccess = checkAccess;

    /// <summary>Registers an asynchronous cleanup callback to run when this scope closes.</summary>
    /// <param name="cleanup">Asynchronous cleanup callback receiving the close cancellation token.</param>
    public void Defer(Func<CancellationToken, Task> cleanup)
    {
        checkAccess();
        ArgumentNullException.ThrowIfNull(cleanup);
        if (closing) throw new InvalidOperationException("Cleanup scope is already closing");
        callbacks.Add(cleanup);
    }

    /// <summary>Registers a synchronous cleanup callback to run when this scope closes.</summary>
    /// <param name="cleanup">Synchronous cleanup action.</param>
    public void Defer(Action cleanup)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        Defer(_ => { cleanup(); return Task.CompletedTask; });
    }

    /// <summary>Registers a disposable resource for disposal when this scope closes and returns it.</summary>
    /// <typeparam name="T">Disposable resource type.</typeparam>
    /// <param name="resource">Resource to dispose on scope close.</param>
    /// <returns>The same <paramref name="resource"/> instance.</returns>
    public T Own<T>(T resource) where T : IDisposable
    {
        ArgumentNullException.ThrowIfNull(resource);
        Defer(resource.Dispose);
        return resource;
    }

    /// <summary>Registers an asynchronously disposable resource for disposal when this scope closes and returns it.</summary>
    /// <typeparam name="T">Asynchronously disposable resource type.</typeparam>
    /// <param name="resource">Resource to dispose asynchronously on scope close.</param>
    /// <returns>The same <paramref name="resource"/> instance.</returns>
    public T OwnAsync<T>(T resource) where T : IAsyncDisposable
    {
        ArgumentNullException.ThrowIfNull(resource);
        Defer(_ => resource.DisposeAsync().AsTask());
        return resource;
    }

    /// <summary>Creates a nested cleanup scope that automatically closes when this scope closes.</summary>
    /// <returns>The created child cleanup scope.</returns>
    public CleanupScope CreateScope()
    {
        var child = new CleanupScope(checkAccess);
        Defer(child.CloseAsync);
        return child;
    }

    /// <summary>Runs all registered cleanup callbacks in reverse registration order; idempotent across repeated calls.</summary>
    /// <param name="cancellation">Cancellation token passed to registered asynchronous cleanup callbacks.</param>
    /// <returns>A task that completes when all cleanup callbacks have finished.</returns>
    public Task CloseAsync(CancellationToken cancellation = default)
    {
        checkAccess();
        if (completion != null) return completion;
        // Publish completion before invoking user code, including synchronous callbacks.
        closing = true;
        var done = new TaskCompletionSource();
        completion = done.Task;
        _ = Run(done, cancellation);
        return completion;
    }

    async Task Run(TaskCompletionSource done, CancellationToken cancellation)
    {
        List<Exception> errors = new();
        for (int i = callbacks.Count - 1; i >= 0; i--)
        {
            try { await callbacks[i](cancellation); }
            catch (Exception error) { errors.Add(error); }
        }
        callbacks.Clear();
        if (errors.Count == 0) done.SetResult();
        else done.SetException(new AggregateException("Fixture cleanup failed", errors));
    }
}
