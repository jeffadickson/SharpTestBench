using System.Numerics;
using System.Runtime.InteropServices;

namespace SharpTestBench;

/// <summary>Port direction metadata reported by a direct Verilator or VeloSim model.</summary>
public enum DirectPortDirection
{
    /// <summary>Input port driven by the testbench.</summary>
    Input = 1,
    /// <summary>Output port observed by the testbench.</summary>
    Output = 2,
    /// <summary>Bidirectional inout port.</summary>
    InOut = 3,
    /// <summary>Internal signal or register.</summary>
    Internal = 5
}

/// <summary>Immutable descriptor for a signal exposed by a direct Verilator or VeloSim model.</summary>
/// <param name="Id">Zero-based model signal identifier.</param>
/// <param name="Name">Signal name (unqualified or hierarchical).</param>
/// <param name="Width">Bit width of the signal.</param>
/// <param name="Direction">Port direction.</param>
/// <param name="IsSigned">Whether the HDL declaration is signed.</param>
/// <param name="TwoState">Whether the model stores two-state values only.</param>
public readonly record struct DirectSignalInfo(
    int Id,
    string Name,
    int Width,
    DirectPortDirection Direction,
    bool IsSigned = false,
    bool TwoState = false);

/// <summary>Four-state 64-bit signal word matching VeloSim's <c>W64</c> and Verilator scalar ports.</summary>
/// <param name="Value">Bit values (1 where known 1).</param>
/// <param name="Unknown">Bit mask where bit is X.</param>
/// <param name="HighZ">Bit mask where bit is Z.</param>
/// <param name="Width">Bit width (1..64).</param>
public readonly record struct DirectWord64(ulong Value, ulong Unknown, ulong HighZ, int Width)
{
    /// <summary>Bit mask covering <see cref="Width"/> bits.</summary>
    public ulong Mask => Width >= 64 ? ulong.MaxValue : Width <= 0 ? 0UL : (1UL << Width) - 1UL;

    /// <summary>Whether all bits within <see cref="Width"/> are known (0 or 1).</summary>
    public bool IsKnown => ((Unknown | HighZ) & Mask) == 0UL;

    /// <summary>Creates a known two-state word masked to <paramref name="width"/> bits.</summary>
    public static DirectWord64 FromUInt64(ulong value, int width)
    {
        if (width < 1 || width > 64) throw new ArgumentOutOfRangeException(nameof(width));
        ulong mask = width == 64 ? ulong.MaxValue : (1UL << width) - 1UL;
        return new(value & mask, 0UL, 0UL, width);
    }

    /// <summary>Creates an all-X word of <paramref name="width"/> bits.</summary>
    public static DirectWord64 AllX(int width)
    {
        if (width < 1 || width > 64) throw new ArgumentOutOfRangeException(nameof(width));
        ulong mask = width == 64 ? ulong.MaxValue : (1UL << width) - 1UL;
        return new(0UL, mask, 0UL, width);
    }

    /// <summary>Converts this word to a typed 4-state <see cref="LogicVector{W}"/>.</summary>
    public LogicVector<W> ToLogicVector<W>() where W : struct, IWidth
    {
        if (Width != SharpTestBench.Width<W>.Bits)
            throw new InvalidOperationException($"Signal width {Width} does not match {SharpTestBench.Width<W>.Bits}.");
        ulong m = Mask;
        ulong z = HighZ & m;
        ulong unk = (Unknown | HighZ) & m;
        return new LogicVector<W>(new BigInteger(Value & m & ~unk), new BigInteger(unk), new BigInteger(z));
    }

    /// <summary>Converts a typed 4-state <see cref="LogicVector{W}"/> into a <see cref="DirectWord64"/>.</summary>
    public static DirectWord64 FromLogicVector<W>(LogicVector<W> vector) where W : struct, IWidth
    {
        int w = SharpTestBench.Width<W>.Bits;
        if (w > 64) throw new NotSupportedException($"DirectWord64 supports up to 64 bits (got {w}).");
        ulong mask = w == 64 ? ulong.MaxValue : (1UL << w) - 1UL;
        ulong v = (ulong)(vector.Value & mask);
        ulong z = (ulong)(vector.HighZ & mask);
        ulong x = (ulong)((vector.Unknown & ~vector.HighZ) & mask);
        return new(v, x, z, w);
    }
}

/// <summary>
/// Direct in-process simulator model contract compatible with both Verilator C++ direct shims
/// and VeloSim's managed C# <c>IVpiModel</c> / C++ <c>vsrtl::Model</c> runtimes.
/// </summary>
public interface IDirectSimModel
{
    /// <summary>Backend identifier such as <c>verilator-direct</c> or <c>velosim-direct</c>.</summary>
    string BackendName { get; }

    /// <summary>Top-level HDL module name.</summary>
    string ModelName { get; }

    /// <summary>Exposed model signals in stable zero-based ID order.</summary>
    IReadOnlyList<DirectSignalInfo> Signals { get; }

    /// <summary>Current simulation timestamp in simulator time units.</summary>
    ulong Time { get; }

    /// <summary>Whether the model executed <c>$finish</c> or terminated.</summary>
    bool GotFinish { get; }

    /// <summary>Advances simulation time by <paramref name="delta"/> units.</summary>
    void TimeInc(ulong delta);

    /// <summary>Evaluates combinational and sequential logic at the current timestamp.</summary>
    void Eval();

    /// <summary>Runs final cleanup blocks at end of simulation.</summary>
    void Final();

    /// <summary>Resolves a signal ID by name, returning <c>-1</c> if absent.</summary>
    int SignalByName(string name);

    /// <summary>Reads the current 4-state value of signal <paramref name="signalId"/>.</summary>
    DirectWord64 GetSignal(int signalId);

    /// <summary>Writes a 4-state value to signal <paramref name="signalId"/>.</summary>
    void PutSignal(int signalId, DirectWord64 value);

    /// <summary>Forces a signal to <paramref name="value"/> until released.</summary>
    void ForceSignal(int signalId, DirectWord64 value) => PutSignal(signalId, value);

    /// <summary>Releases a previously forced signal.</summary>
    void ReleaseSignal(int signalId) { }

    /// <summary>Whether this model supports binary state checkpoints (e.g., Verilator <c>VerilatedSave</c> or VeloSim <c>VSCP</c>).</summary>
    bool SupportsCheckpoint => false;

    /// <summary>Saves complete simulation state to <paramref name="path"/>.</summary>
    void SaveCheckpoint(string path) => throw new NotSupportedException($"{BackendName} model '{ModelName}' does not support checkpoints.");

    /// <summary>Restores complete simulation state from <paramref name="path"/>.</summary>
    void RestoreCheckpoint(string path) => throw new NotSupportedException($"{BackendName} model '{ModelName}' does not support checkpoints.");
}

/// <summary>Width-checked typed handle over a signal inside a <see cref="DirectSimSession"/>.</summary>
/// <typeparam name="W">Compile-time bit width.</typeparam>
public sealed class DirectPort<W> where W : struct, IWidth
{
    readonly DirectSimSession session;

    /// <summary>Model signal identifier.</summary>
    public int SignalId { get; }

    /// <summary>Signal metadata from the direct model.</summary>
    public DirectSignalInfo Info { get; }

    internal DirectPort(DirectSimSession session, DirectSignalInfo info)
    {
        if (info.Width != Width<W>.Bits)
            throw new ArgumentException($"Signal '{info.Name}' is {info.Width}-bit, expected {Width<W>.Bits}-bit.");
        this.session = session;
        SignalId = info.Id;
        Info = info;
    }

    /// <summary>Reads the current 4-state value as a typed <see cref="LogicVector{W}"/>.</summary>
    public LogicVector<W> Read() => session.Model.GetSignal(SignalId).ToLogicVector<W>();

    /// <summary>Reads the current known unsigned value as <see cref="UInt{W}"/>.</summary>
    public UInt<W> ReadUInt()
    {
        var w = session.Model.GetSignal(SignalId);
        if (!w.IsKnown) throw new InvalidOperationException($"Signal '{Info.Name}' contains X/Z bits.");
        return new UInt<W>(new BigInteger(w.Value & w.Mask));
    }

    /// <summary>Writes a known <see cref="UInt{W}"/> immediately to the direct model.</summary>
    public void Write(UInt<W> value) =>
        session.Model.PutSignal(SignalId, DirectWord64.FromUInt64((ulong)value.Value, Info.Width));

    /// <summary>Writes a 4-state <see cref="LogicVector{W}"/> immediately to the direct model.</summary>
    public void Write(LogicVector<W> value) =>
        session.Model.PutSignal(SignalId, DirectWord64.FromLogicVector(value));

    /// <summary>Schedules a deferred NBA-style deposit applied on the next <see cref="DirectSimSession.Eval"/>.</summary>
    public void Deposit(UInt<W> value) =>
        session.Deposit(SignalId, DirectWord64.FromUInt64((ulong)value.Value, Info.Width));

    /// <summary>Forces the signal to <paramref name="value"/> until <see cref="Release"/> is called.</summary>
    public void Force(UInt<W> value) =>
        session.Model.ForceSignal(SignalId, DirectWord64.FromUInt64((ulong)value.Value, Info.Width));

    /// <summary>Releases any active force on this signal.</summary>
    public void Release() => session.Model.ReleaseSignal(SignalId);
}

/// <summary>
/// Zero-GPI, zero-Python in-process simulation session wrapping an <see cref="IDirectSimModel"/>
/// (Direct Verilator or VeloSim C#/C++). Multiple sessions can run concurrently across CPU cores
/// because no global simulator or Python GIL state is shared.
/// </summary>
public sealed class DirectSimSession : IDisposable
{
    readonly List<(int SignalId, DirectWord64 Value)> deferred = [];
    readonly DirectWord64[] snapshot;
    readonly List<EdgeSubscription> subscriptions = [];
    bool disposed;

    /// <summary>Underlying direct Verilator or VeloSim model.</summary>
    public IDirectSimModel Model { get; }

    /// <summary>Current simulation timestamp.</summary>
    public ulong Time => Model.Time;

    /// <summary>Creates a direct simulation session bound to <paramref name="model"/>.</summary>
    public DirectSimSession(IDirectSimModel model)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        snapshot = new DirectWord64[model.Signals.Count];
        RefreshSnapshot();
    }

    /// <summary>Returns a compile-time width-checked handle for signal <paramref name="name"/>.</summary>
    public DirectPort<W> Port<W>(string name) where W : struct, IWidth
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        int id = Model.SignalByName(name);
        if (id < 0 || id >= Model.Signals.Count)
            throw new KeyNotFoundException($"Signal '{name}' not found on {Model.BackendName} model '{Model.ModelName}'.");
        return new DirectPort<W>(this, Model.Signals[id]);
    }

    /// <summary>Queues a deferred write applied before the next <see cref="Eval"/>.</summary>
    public void Deposit(int signalId, DirectWord64 value) => deferred.Add((signalId, value));

    /// <summary>Flushes deferred deposits, evaluates the model, and notifies edge observers.</summary>
    public void Eval()
    {
        if (deferred.Count > 0)
        {
            foreach (var (id, val) in deferred) Model.PutSignal(id, val);
            deferred.Clear();
        }
        Model.Eval();
        NotifyObservers();
    }

    /// <summary>Advances simulation time by <paramref name="delta"/> and evaluates the model.</summary>
    public void Step(ulong delta)
    {
        Model.TimeInc(delta);
        Eval();
    }

    /// <summary>Drives one full clock cycle (rising then falling edge) on <paramref name="clock"/>.</summary>
    public void TickClock(DirectPort<W1> clock, ulong halfPeriod = 5)
    {
        ArgumentNullException.ThrowIfNull(clock);
        clock.Write(new UInt<W1>(1));
        Step(halfPeriod);
        clock.Write(new UInt<W1>(0));
        Step(halfPeriod);
    }

    /// <summary>Drives <paramref name="cycles"/> full clock cycles, invoking an optional per-rising-edge callback.</summary>
    public void RunCycles(DirectPort<W1> clock, int cycles, ulong halfPeriod = 5, Action<int>? onRisingEdge = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfNegative(cycles);
        for (int c = 0; c < cycles; c++)
        {
            clock.Write(new UInt<W1>(1));
            Step(halfPeriod);
            onRisingEdge?.Invoke(c);
            clock.Write(new UInt<W1>(0));
            Step(halfPeriod);
        }
    }

    /// <summary>Registers a rising-edge observer on a 1-bit signal and returns a disposable subscription.</summary>
    public IDisposable OnRisingEdge(DirectPort<W1> signal, Action<ulong> callback)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(callback);
        var sub = new EdgeSubscription(subscriptions, signal.SignalId, EdgeMode.Rising, callback);
        subscriptions.Add(sub);
        return sub;
    }

    /// <summary>Creates a <see cref="StateCheckpointManager"/> backed by this model's native checkpoint hooks.</summary>
    public StateCheckpointManager CreateCheckpointManager() =>
        new(new DirectSimStateBackend(this));

    /// <summary>
    /// Executes independent direct simulation workloads concurrently across CPU cores using isolated
    /// model instances (zero GIL, zero shared native globals).
    /// </summary>
    public static async Task<IReadOnlyList<TResult>> RunParallelAsync<TModel, TResult>(
        int workerCount,
        Func<int, TModel> modelFactory,
        Func<int, DirectSimSession, CancellationToken, TResult> work,
        CancellationToken cancellationToken = default)
        where TModel : IDirectSimModel
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(workerCount, 1);
        ArgumentNullException.ThrowIfNull(modelFactory);
        ArgumentNullException.ThrowIfNull(work);

        var tasks = new Task<TResult>[workerCount];
        for (int i = 0; i < workerCount; i++)
        {
            int workerId = i;
            tasks[i] = Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var session = new DirectSimSession(modelFactory(workerId));
                return work(workerId, session, cancellationToken);
            }, cancellationToken);
        }
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    internal void RefreshSnapshot()
    {
        for (int i = 0; i < snapshot.Length; i++)
            snapshot[i] = Model.GetSignal(i);
    }

    void NotifyObservers()
    {
        for (int i = 0; i < snapshot.Length; i++)
        {
            var cur = Model.GetSignal(i);
            var prev = snapshot[i];
            if (cur == prev) continue;
            snapshot[i] = cur;
            bool wasOne = prev.IsKnown && (prev.Value & 1UL) != 0UL;
            bool isOne = cur.IsKnown && (cur.Value & 1UL) != 0UL;
            if (subscriptions.Count == 0) continue;
            foreach (var sub in subscriptions.ToArray())
            {
                if (sub.SignalId != i) continue;
                if (sub.Mode == EdgeMode.Rising && !wasOne && isOne)
                    sub.Callback(Model.Time);
                else if (sub.Mode == EdgeMode.Falling && wasOne && !isOne)
                    sub.Callback(Model.Time);
                else if (sub.Mode == EdgeMode.Any)
                    sub.Callback(Model.Time);
            }
        }
    }

    /// <summary>Finalizes the underlying direct model.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Model.Final();
    }

    enum EdgeMode { Rising, Falling, Any }

    sealed class EdgeSubscription(List<EdgeSubscription> owner, int signalId, EdgeMode mode, Action<ulong> callback) : IDisposable
    {
        public int SignalId { get; } = signalId;
        public EdgeMode Mode { get; } = mode;
        public Action<ulong> Callback { get; } = callback;
        public void Dispose() => owner.Remove(this);
    }

    sealed class DirectSimStateBackend(DirectSimSession session) : ISimStateBackend
    {
        readonly Dictionary<ulong, string> files = [];
        ulong nextId;

        public bool IsSupported => session.Model.SupportsCheckpoint;

        public ulong Save()
        {
            if (!IsSupported)
                throw new NotSupportedException($"{session.Model.BackendName} model '{session.Model.ModelName}' does not support checkpoints.");
            ulong id = ++nextId;
            string path = Path.Combine(Path.GetTempPath(), $"stb-direct-ckpt-{Guid.NewGuid():N}.ckpt");
            session.Model.SaveCheckpoint(path);
            files[id] = path;
            return id;
        }

        public void Restore(ulong snapshotId)
        {
            if (!files.TryGetValue(snapshotId, out string? path))
                throw new KeyNotFoundException($"Unknown direct checkpoint snapshot {snapshotId}.");
            session.Model.RestoreCheckpoint(path);
            session.RefreshSnapshot();
        }

        public void Discard(ulong snapshotId)
        {
            if (files.Remove(snapshotId, out string? path) && File.Exists(path))
                File.Delete(path);
        }
    }
}

/// <summary>
/// In-process <see cref="IDirectSimModel"/> backed by a native compiled shared library
/// (for example VeloSim <c>V&lt;Top&gt;_direct.dll</c> / <c>.so</c> exporting <c>vs_direct_*</c>).
/// Each instance owns an independent native <c>vsrtl::Model</c> handle with zero shared globals.
/// </summary>
public sealed unsafe class NativeDirectSimModel : IDirectSimModel, IDisposable
{
    readonly IntPtr library;
    readonly IntPtr handle;
    readonly delegate* unmanaged[Cdecl]<void*> fnCreate;
    readonly delegate* unmanaged[Cdecl]<void*, void> fnDestroy;
    readonly delegate* unmanaged[Cdecl]<void*, byte*> fnModelName;
    readonly delegate* unmanaged[Cdecl]<void*, int> fnSignalCount;
    readonly delegate* unmanaged[Cdecl]<void*, int, byte**, int*, int*, int*, int*, int> fnSignalInfo;
    readonly delegate* unmanaged[Cdecl]<void*, byte*, int> fnFindSignal;
    readonly delegate* unmanaged[Cdecl]<void*, int, ulong*, ulong*, ulong*, int*, int> fnGet64;
    readonly delegate* unmanaged[Cdecl]<void*, int, ulong, ulong, ulong, int, int> fnPut64;
    readonly delegate* unmanaged[Cdecl]<void*, ulong> fnTime;
    readonly delegate* unmanaged[Cdecl]<void*, ulong, void> fnTimeInc;
    readonly delegate* unmanaged[Cdecl]<void*, void> fnEval;
    readonly delegate* unmanaged[Cdecl]<void*, void> fnFinal;
    readonly delegate* unmanaged[Cdecl]<void*, int> fnGotFinish;

    readonly IReadOnlyList<DirectSignalInfo> signals;
    bool finalized;
    bool disposed;

    /// <summary>Loads <paramref name="libraryPath"/> and instantiates a new isolated native direct model.</summary>
    /// <param name="libraryPath">Path to the shared library exporting the <c>vs_direct_*</c> C ABI.</param>
    /// <param name="backendName">Optional backend identifier reported by <see cref="BackendName"/>.</param>
    public NativeDirectSimModel(string libraryPath, string backendName = "velosim-direct")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(backendName);
        BackendName = backendName;

        library = NativeLibrary.Load(Path.GetFullPath(libraryPath));
        try
        {
            fnCreate = (delegate* unmanaged[Cdecl]<void*>)NativeLibrary.GetExport(library, "vs_direct_create");
            fnDestroy = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(library, "vs_direct_destroy");
            fnModelName = (delegate* unmanaged[Cdecl]<void*, byte*>)NativeLibrary.GetExport(library, "vs_direct_model_name");
            fnSignalCount = (delegate* unmanaged[Cdecl]<void*, int>)NativeLibrary.GetExport(library, "vs_direct_signal_count");
            fnSignalInfo = (delegate* unmanaged[Cdecl]<void*, int, byte**, int*, int*, int*, int*, int>)NativeLibrary.GetExport(library, "vs_direct_signal_info");
            fnFindSignal = (delegate* unmanaged[Cdecl]<void*, byte*, int>)NativeLibrary.GetExport(library, "vs_direct_find_signal");
            fnGet64 = (delegate* unmanaged[Cdecl]<void*, int, ulong*, ulong*, ulong*, int*, int>)NativeLibrary.GetExport(library, "vs_direct_get64");
            fnPut64 = (delegate* unmanaged[Cdecl]<void*, int, ulong, ulong, ulong, int, int>)NativeLibrary.GetExport(library, "vs_direct_put64");
            fnTime = (delegate* unmanaged[Cdecl]<void*, ulong>)NativeLibrary.GetExport(library, "vs_direct_time");
            fnTimeInc = (delegate* unmanaged[Cdecl]<void*, ulong, void>)NativeLibrary.GetExport(library, "vs_direct_time_inc");
            fnEval = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(library, "vs_direct_eval");
            fnFinal = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(library, "vs_direct_final");
            fnGotFinish = (delegate* unmanaged[Cdecl]<void*, int>)NativeLibrary.GetExport(library, "vs_direct_got_finish");

            handle = (IntPtr)fnCreate();
            if (handle == IntPtr.Zero)
                throw new InvalidOperationException($"vs_direct_create() returned null for '{libraryPath}'.");

            ModelName = Marshal.PtrToStringUTF8((IntPtr)fnModelName((void*)handle)) ?? string.Empty;
            int count = fnSignalCount((void*)handle);
            var list = new DirectSignalInfo[count];
            for (int i = 0; i < count; i++)
            {
                byte* namePtr = null;
                int width = 0, dir = 0, isSigned = 0, twoState = 0;
                int rc = fnSignalInfo((void*)handle, i, &namePtr, &width, &dir, &isSigned, &twoState);
                if (rc != 0)
                    throw new InvalidOperationException($"vs_direct_signal_info({i}) failed with {rc}.");
                string sigName = Marshal.PtrToStringUTF8((IntPtr)namePtr) ?? $"sig_{i}";
                var mappedDir = dir switch
                {
                    1 => DirectPortDirection.Input,
                    2 => DirectPortDirection.Output,
                    3 => DirectPortDirection.InOut,
                    _ => DirectPortDirection.Internal
                };
                list[i] = new DirectSignalInfo(i, sigName, width, mappedDir, isSigned != 0, twoState != 0);
            }
            signals = Array.AsReadOnly(list);
        }
        catch
        {
            if (handle != IntPtr.Zero && fnDestroy != null) fnDestroy((void*)handle);
            NativeLibrary.Free(library);
            throw;
        }
    }

    /// <inheritdoc />
    public string BackendName { get; }

    /// <inheritdoc />
    public string ModelName { get; }

    /// <inheritdoc />
    public IReadOnlyList<DirectSignalInfo> Signals => signals;

    /// <inheritdoc />
    public ulong Time => fnTime((void*)handle);

    /// <inheritdoc />
    public bool GotFinish => fnGotFinish((void*)handle) != 0;

    /// <inheritdoc />
    public void TimeInc(ulong delta) => fnTimeInc((void*)handle, delta);

    /// <inheritdoc />
    public void Eval() => fnEval((void*)handle);

    /// <inheritdoc />
    public void Final()
    {
        if (finalized || disposed) return;
        finalized = true;
        fnFinal((void*)handle);
    }

    /// <inheritdoc />
    public int SignalByName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        IntPtr utf8 = Marshal.StringToCoTaskMemUTF8(name);
        try
        {
            return fnFindSignal((void*)handle, (byte*)utf8);
        }
        finally
        {
            Marshal.FreeCoTaskMem(utf8);
        }
    }

    /// <inheritdoc />
    public DirectWord64 GetSignal(int signalId)
    {
        ulong v = 0, x = 0, z = 0;
        int w = 0;
        int rc = fnGet64((void*)handle, signalId, &v, &x, &z, &w);
        if (rc != 0)
            throw new ArgumentOutOfRangeException(nameof(signalId), $"Signal {signalId} read failed ({rc}).");
        return new DirectWord64(v, x, z, w);
    }

    /// <inheritdoc />
    public void PutSignal(int signalId, DirectWord64 value)
    {
        int rc = fnPut64((void*)handle, signalId, value.Value, value.Unknown, value.HighZ, value.Width);
        if (rc != 0)
            throw new ArgumentOutOfRangeException(nameof(signalId), $"Signal {signalId} write failed ({rc}).");
    }

    /// <summary>Finalizes and destroys the native model instance and releases the loaded shared library handle.</summary>
    public void Dispose()
    {
        if (disposed) return;
        try
        {
            Final();
        }
        finally
        {
            disposed = true;
            if (handle != IntPtr.Zero)
                fnDestroy((void*)handle);
            if (library != IntPtr.Zero)
                NativeLibrary.Free(library);
        }
    }
}
