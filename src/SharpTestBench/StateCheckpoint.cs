namespace SharpTestBench;

/// <summary>Backend abstraction for saving, restoring, and discarding simulator state snapshots.</summary>
public interface ISimStateBackend
{
    /// <summary>True when state checkpointing is currently active.</summary>
    bool IsSupported { get; }
    /// <summary>Save current state and return an opaque nonzero snapshot identifier.</summary>
    ulong Save();
    /// <summary>Restore simulator state to a previously saved snapshot identifier.</summary>
    void Restore(ulong snapshotId);
    /// <summary>Discard a previously saved snapshot identifier and release its memory.</summary>
    void Discard(ulong snapshotId);
}

/// <summary>Native C ABI v1 checkpoint backend delegating to <c>cs_v1_checkpoint_*</c> (feature bit 8).</summary>
public sealed class NativeStateBackend : ISimStateBackend
{
    readonly SimRuntime runtime;

    /// <summary>Create a native checkpoint backend bound to <paramref name="runtime"/>.</summary>
    /// <param name="runtime">Active simulation runtime.</param>
    public NativeStateBackend(SimRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        this.runtime = runtime;
    }

    /// <inheritdoc />
    public bool IsSupported
    {
        get
        {
            runtime.CheckThread();
            return (runtime.NativeFeatures & 256) != 0 && Native.cs_v1_checkpoint_supported() != 0;
        }
    }

    /// <inheritdoc />
    public ulong Save()
    {
        runtime.CheckThread();
        if (!IsSupported)
            throw new NotSupportedException($"State checkpointing is unavailable on '{runtime.Simulator}': no active native checkpoint provider.");
        int rc = Native.cs_v1_checkpoint_save(out ulong id);
        if (rc != 0 || id == 0)
            throw new InvalidOperationException($"Native checkpoint save failed (status {rc}).");
        return id;
    }

    /// <inheritdoc />
    public void Restore(ulong snapshotId)
    {
        runtime.CheckThread();
        runtime.DiscardWrites();
        int rc = Native.cs_v1_checkpoint_restore(snapshotId);
        if (rc != 0)
            throw new InvalidOperationException($"Native checkpoint restore failed for snapshot {snapshotId} (status {rc}).");
    }

    /// <inheritdoc />
    public void Discard(ulong snapshotId)
    {
        runtime.CheckThread();
        int rc = Native.cs_v1_checkpoint_discard(snapshotId);
        if (rc != 0)
            throw new InvalidOperationException($"Native checkpoint discard failed for snapshot {snapshotId} (status {rc}).");
    }
}

/// <summary>Owned handle to a captured simulator state snapshot.</summary>
public sealed class StateCheckpoint : IDisposable
{
    readonly ISimStateBackend backend;
    bool disposed;

    internal StateCheckpoint(ISimStateBackend backend, string name, ulong snapshotId)
    {
        this.backend = backend;
        Name = name;
        SnapshotId = snapshotId;
    }

    /// <summary>Diagnostic label assigned to this checkpoint.</summary>
    public string Name { get; }
    /// <summary>Backend-assigned snapshot identifier.</summary>
    public ulong SnapshotId { get; }

    /// <summary>Restore the simulator back to this checkpoint.</summary>
    public void Restore()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        backend.Restore(SnapshotId);
    }

    /// <summary>Release backend storage associated with this checkpoint.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        backend.Discard(SnapshotId);
    }
}

/// <summary>Outcome of one forked experiment branch executed from a shared checkpoint.</summary>
/// <typeparam name="T">Result type returned by the branch.</typeparam>
/// <param name="BranchName">Label of the branch.</param>
/// <param name="Succeeded">True when the branch completed without throwing.</param>
/// <param name="Result">Branch return value on success.</param>
/// <param name="Error">Captured exception on failure.</param>
public sealed record ForkBranchOutcome<T>(string BranchName, bool Succeeded, T? Result, Exception? Error);

/// <summary>Manages simulator state checkpoints and isolated branch/fault-injection experiments.</summary>
public sealed class StateCheckpointManager
{
    readonly ISimStateBackend backend;

    /// <summary>Create a checkpoint manager over an explicit backend.</summary>
    public StateCheckpointManager(ISimStateBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        this.backend = backend;
    }

    /// <summary>Create a checkpoint manager bound to the native simulator runtime.</summary>
    public StateCheckpointManager(SimRuntime runtime) : this(new NativeStateBackend(runtime)) { }

    /// <summary>True when the underlying simulator backend supports state checkpointing.</summary>
    public bool IsSupported => backend.IsSupported;

    /// <summary>Capture a named checkpoint of the current simulator state.</summary>
    /// <param name="name">Diagnostic label (for example <c>post-boot</c>).</param>
    /// <returns>Disposable checkpoint handle.</returns>
    public StateCheckpoint Save(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new(backend, name, backend.Save());
    }

    /// <summary>Execute multiple isolated experiment branches (such as SEU/fault injections) from a single checkpoint,
    /// restoring the exact checkpoint state before every branch and once again after the final branch.</summary>
    /// <typeparam name="T">Branch result type.</typeparam>
    /// <param name="checkpoint">Base state checkpoint to fork from.</param>
    /// <param name="branches">Named branch delegates to run in isolation.</param>
    /// <returns>Ordered outcomes for every branch.</returns>
    public async Task<IReadOnlyList<ForkBranchOutcome<T>>> RunForkedAsync<T>(
        StateCheckpoint checkpoint,
        IReadOnlyList<(string Name, Func<Task<T>> Body)> branches)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(branches);
        var outcomes = new List<ForkBranchOutcome<T>>(branches.Count);
        try
        {
            foreach (var (name, body) in branches)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(name);
                ArgumentNullException.ThrowIfNull(body);
                checkpoint.Restore();
                try
                {
                    T value = await body();
                    outcomes.Add(new(name, true, value, null));
                }
                catch (Exception ex)
                {
                    outcomes.Add(new(name, false, default, ex));
                }
            }
        }
        finally
        {
            checkpoint.Restore();
        }
        return outcomes;
    }
}
