using System.Collections.Concurrent;

namespace SharpTestBench;
/// <summary>Current callback phase within a simulation time step.</summary>
public enum SimPhase
{
    /// <summary>Start of a time step or timer callback before value changes settle.</summary>
    Beginning,
    /// <summary>Value-change (edge) callback phase.</summary>
    ValueChange,
    /// <summary>Read-write synchronization phase where deferred deposits are applied.</summary>
    ReadWrite,
    /// <summary>Read-only synchronization phase where writes are forbidden.</summary>
    ReadOnly
}

/// <summary>Scheduling and hold semantics for writing an HDL signal.</summary>
public enum WriteAction
{
    /// <summary>Deferred deposit applied in the current time step's ReadWrite phase.</summary>
    Deposit = 0,
    /// <summary>Forces the signal to a value until explicitly released.</summary>
    Force = 1,
    /// <summary>Releases a previously forced signal.</summary>
    Release = 2,
    /// <summary>Applies the write immediately without waiting for ReadWrite.</summary>
    Immediate = 3
}

/// <summary>Kind of native simulator callback dispatched by the runtime.</summary>
public enum CallbackKind
{
    /// <summary>Start-of-simulation callback.</summary>
    Start,
    /// <summary>End-of-simulation callback.</summary>
    End,
    /// <summary>Timed delay callback.</summary>
    Timer,
    /// <summary>Signal value-change callback.</summary>
    Edge,
    /// <summary>Read-write synchronization callback.</summary>
    ReadWrite,
    /// <summary>Read-only synchronization callback.</summary>
    ReadOnly,
    /// <summary>Next simulation time-step callback.</summary>
    NextStep
}

/// <summary>An immutable snapshot of an actual native callback; Time is in simulator steps.</summary>
/// <param name="Kind">Native callback category.</param>
/// <param name="Time">Simulator time when the callback fired.</param>
/// <param name="Trigger">Original native trigger object, or null for an internal runtime callback.</param>
public readonly record struct SimulatorCallbackInfo(CallbackKind Kind, ulong Time, Trigger? Trigger);

/// <summary>Single-threaded bridge runtime coordinating native simulator callbacks, writes, and continuations.</summary>
public sealed class SimRuntime
{
    internal static SimRuntime? Active;
    readonly int owner = Environment.CurrentManagedThreadId;
    readonly ConcurrentQueue<Action> ready = new();
    readonly Dictionary<nint, Registration> registrations = new();
    readonly record struct PendingWrite(Action Apply, int? Numeric);
    readonly OrderedDictionary<nint, PendingWrite> writes = new();
    readonly HashSet<IDisposable> nativeResources = new();
    internal readonly ulong NativeFeatures;
    internal bool BatchTransfers => PerformanceOptions.BatchTransfers && (NativeFeatures & 8) != 0;
    /// <summary>Root native owners until explicit cancellation/disposal; used in leak detection.</summary>
    internal void OwnNative(IDisposable resource) { CheckThread(); nativeResources.Add(resource); }
    internal void ReleaseNative(IDisposable resource) { CheckThread(); nativeResources.Remove(resource); }
    /// <summary>Dispatch a rare native clock failure in timer context without crossing an exception through C.</summary>
    internal void NativeNotification(Action action)
    {
        CheckThread(); Phase = SimPhase.Beginning; appliedPreviews.Clear(); action(); Drain();
    }
    /// <summary>Stop native timers and release owned VPI handles while the simulator is still alive.</summary>
    void ReleaseNativeResources()
    {
        List<Exception>? errors = null;
        try
        {
            foreach (var resource in nativeResources.ToArray())
            {
                try { resource.Dispose(); }
                catch (Exception e) { (errors ??= []).Add(e); }
            }
        }
        finally
        {
            if ((NativeFeatures & 4) != 0) Native.cs_v1_clear_direct();
        }
        if (errors is { Count: 1 })
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is { Count: > 1 })
            throw new AggregateException("Failed to release native simulator resources", errors);
    }
    readonly OrderedDictionary<nint, Func<string>> writePreviews = new();
    readonly Dictionary<nint, Func<string>> appliedPreviews = new();
    readonly Native.Callback callback;
    readonly SimContext context;
    long nextId;
    bool draining;
    Registration? writeCallback;
    /// <summary>Current simulation callback phase.</summary>
    public SimPhase Phase { get; private set; } = SimPhase.Beginning;
    SimulatorCallbackInfo? lastSimulatorCallback;

    /// <summary>
    /// Last dispatched native callback, including internal deadline/write callbacks.
    /// Null before the first native callback. Managed events and Yield do not change
    /// this snapshot. Read it on the simulator thread; it is runtime-wide, not job-local.
    /// </summary>
    public SimulatorCallbackInfo? LastSimulatorCallback
    {
        get { CheckThread(); return lastSimulatorCallback; }
    }

    string? simulator;
    /// <summary>Simulator product name reported by the native GPI backend.</summary>
    public string Simulator
    {
        get
        {
            CheckThread();
            return simulator ??= Native.Text(Native.gpi_get_simulator_product());
        }
    }

    SimulatorCapabilities? capabilities;
    /// <summary>Conservative capability policy for the active simulator and native ABI.</summary>
    public SimulatorCapabilities Capabilities
    {
        get { CheckThread(); return capabilities ??= SimulatorCapabilities.Describe(Simulator, NativeFeatures); }
    }
    /// <summary>True when four-state writes are supported by the active simulator.</summary>
    public bool SupportsFourState => Capabilities[SimulatorFeature.FourStateWrites].IsSupported;
    /// <summary>True when force and release operations are supported by the active simulator.</summary>
    public bool SupportsForceRelease => Capabilities[SimulatorFeature.ForceRelease].IsSupported;
    /// <summary>True when nine-state VHDL writes are supported by the active simulator.</summary>
    public bool SupportsNineState => Capabilities[SimulatorFeature.NineStateWrites].IsSupported;
    /// <summary>Count of active native callback registrations (excluding end-of-sim) and owned native resources.</summary>
    public int PendingCallbacks => registrations.Values.Count(r => r.Kind != CallbackKind.End) + nativeResources.Count;

    /// <summary>Simulator time precision as a base-10 exponent (for example, -9 for nanoseconds).</summary>
    public int Precision
    {
        get
        {
            CheckThread();
            Native.gpi_get_sim_precision(out int p);
            return p;
        }
    }

    /// <summary>Optional handler invoked on unhandled runtime errors instead of terminating the simulator immediately.</summary>
    public Action<Exception>? FatalError { get; set; }

    readonly AsyncLocal<CancellationToken> cancellationScope = new();
    internal CancellationToken DefaultCancellation { get => cancellationScope.Value; set => cancellationScope.Value = value; }

    /// <summary>Initializes the single process-wide simulator runtime and verifies the native ABI.</summary>
    public SimRuntime()
    {
        if (Active != null)
            throw new InvalidOperationException("One simulator runtime per process");
        Native.VerifyAbi();
        NativeFeatures = Native.cs_abi_features();
        Active = this;
        callback = Dispatch;
        context = new(this);
    }

    internal bool IsSimulatorThread => Environment.CurrentManagedThreadId == owner;

    /// <summary>Verifies that the caller is executing on the owning simulator thread.</summary>
    public void CheckThread()
    {
        if (!IsSimulatorThread)
            throw new InvalidOperationException("Simulator access requires the simulator thread");
    }

    internal void CheckWrite()
    {
        CheckThread();
        if (Phase == SimPhase.ReadOnly)
            throw new InvalidOperationException("Writes are forbidden in ReadOnly");
    }

    /// <summary>Current simulation time in simulator steps.</summary>
    public ulong Now
    {
        get
        {
            CheckThread();
            Native.gpi_get_sim_time(out uint h, out uint l);
            return ((ulong)h << 32) | l;
        }
    }

    /// <summary>Converts a positive physical duration into an integral count of simulator steps.</summary>
    public ulong Steps(decimal value, TimeUnit unit = TimeUnit.Nanoseconds, TimeRounding rounding = TimeRounding.Error)
        => ConvertSteps(value, unit, rounding, false);

    internal ulong TimerSteps(decimal value, TimeUnit unit, TimeRounding rounding)
        => ConvertSteps(value, unit, rounding, true);

    ulong ConvertSteps(decimal value, TimeUnit unit, TimeRounding rounding, bool clampTimer)
    {
        CheckThread();
        if (!Enum.IsDefined(unit)) throw new ArgumentOutOfRangeException(nameof(unit));
        if (!Enum.IsDefined(rounding)) throw new ArgumentOutOfRangeException(nameof(rounding));
        if (value <= 0)
            throw new ArgumentOutOfRangeException(nameof(value));
        decimal scaled = value;
        if (unit != TimeUnit.Step)
        {
            int shift = (int)unit - Precision;
            for (int i = 0; i < Math.Abs(shift); i++)
                scaled = shift > 0 ? checked(scaled * 10) : scaled / 10;
        }

        decimal integral = rounding switch
        {
            TimeRounding.Floor => decimal.Floor(scaled),
            TimeRounding.Ceiling => decimal.Ceiling(scaled),
            TimeRounding.Nearest => decimal.Round(scaled, 0, MidpointRounding.ToEven),
            _ => scaled == decimal.Truncate(scaled) ? scaled : throw new ArgumentException("Time is not an integral simulator step")};
        if (clampTimer && integral == 0) return 1;
        return integral >= 1 ? checked((ulong)integral) : throw new ArgumentOutOfRangeException(nameof(value), "Timer must consume at least one step");
    }

    internal void Enqueue(Action a) => ready.Enqueue(a);
    internal void Drain()
    {
        CheckThread();
        if (draining)
            return;
        draining = true;
        var old = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            int count = 0;
            while (ready.TryDequeue(out var a))
            {
                if (++count > 1000000)
                    throw new InvalidOperationException("Runaway scheduler: one million continuations without returning to simulator");
                a();
            }
        }
        catch (Exception e)
        {
            Fatal(e);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(old);
            draining = false;
        }
    }

    internal void Fatal(Exception e)
    {
        Console.Error.WriteLine(e);
        if (FatalError is { } f)
            f(e);
        else
            Native.gpi_finish();
    }

    int Dispatch(nint id)
    {
        try
        {
            CheckThread();
            if (!registrations.Remove(id, out var r))
                return 0;
            r.Handle = 0;
            lastSimulatorCallback = new(r.Kind, Now, r.Trigger);
            if (r.Kind == CallbackKind.End)
            {
                ReleaseNativeResources();
                r.Action();
                return 0;
            }

            if (r.Kind != CallbackKind.ReadWrite)
                appliedPreviews.Clear();
            Phase = r.Kind switch
            {
                CallbackKind.ReadOnly => SimPhase.ReadOnly,
                CallbackKind.ReadWrite => SimPhase.ReadWrite,
                CallbackKind.Edge => SimPhase.ValueChange,
                _ => SimPhase.Beginning
            };
            if (Phase == SimPhase.ReadWrite)
                FlushWrites();
            Enqueue(r.Action);
            Drain();
            return 0;
        }
        catch (Exception e)
        {
            Fatal(e);
            return -1;
        }
    }

    internal Registration Register(CallbackKind kind, Action action, ulong delay = 0, nint signal = 0, int edge = 0, Trigger? trigger = null)
    {
        CheckThread();
        if ((kind == CallbackKind.ReadOnly || kind == CallbackKind.ReadWrite) && Phase == SimPhase.ReadOnly)
            throw new InvalidOperationException("Cannot reenter this time step from ReadOnly");
        nint id = checked((nint)(++nextId));
        var r = new Registration(this, id, kind, action, trigger);
        registrations.Add(id, r);
        r.Handle = kind switch
        {
            CallbackKind.Start => Native.gpi_register_start_of_sim_time_callback(callback, id),
            CallbackKind.End => Native.gpi_register_end_of_sim_time_callback(callback, id),
            CallbackKind.Timer => Native.gpi_register_timed_callback(callback, id, delay),
            CallbackKind.Edge => Native.gpi_register_value_change_callback(callback, id, signal, edge),
            CallbackKind.ReadOnly => Native.gpi_register_readonly_callback(callback, id),
            CallbackKind.ReadWrite => Native.gpi_register_readwrite_callback(callback, id),
            CallbackKind.NextStep => Native.gpi_register_nexttime_callback(callback, id),
            _ => 0
        };
        if (r.Handle == 0)
        {
            registrations.Remove(id);
            throw new InvalidOperationException($"Cannot register {kind}");
        }

        return r;
    }

    internal string? PendingBits(nint handle)
    {
        CheckThread();
        return writePreviews.TryGetValue(handle, out var preview) || appliedPreviews.TryGetValue(handle, out preview) ? preview() : null;
    }

    internal void Write(nint handle, Action apply, WriteAction action, Func<string>? preview = null, int? numeric = null)
    {
        CheckWrite();
        if (Native.gpi_is_constant(handle) != 0)
            throw new InvalidOperationException("Cannot write an HDL constant");
        if (!Enum.IsDefined(action))
            throw new ArgumentOutOfRangeException(nameof(action));
        if (action == WriteAction.Force || action == WriteAction.Release)
            Capabilities.Require(SimulatorFeature.ForceRelease);
        if (action != WriteAction.Deposit || Phase == SimPhase.ReadWrite)
        {
            writes.Remove(handle);
            writePreviews.Remove(handle);
            apply();
            appliedPreviews.Remove(handle);
            if (Phase == SimPhase.ReadWrite && action is WriteAction.Deposit or WriteAction.Immediate && preview != null)
                appliedPreviews.Add(handle, preview);
            return;
        }

        writeCallback ??= Register(CallbackKind.ReadWrite, () => writeCallback = null);
        writes.Remove(handle);
        writes.Add(handle, new(apply, numeric));
        writePreviews.Remove(handle);
        if (preview != null)
            writePreviews.Add(handle, preview);
    }

    /// <summary>Flush in last-write order, batching only consecutive eligible numeric deposits.</summary>
    unsafe void FlushWrites()
    {
        if (writes.Count == 0 && writePreviews.Count == 0)
            return;
        var items = writes.ToArray();
        var previews = writePreviews.ToArray();
        writes.Clear();
        writePreviews.Clear();
        // Fixed-size chunks bound stack use. Non-numeric writes remain ordering barriers.
        Span<Native.U32Write> batch = stackalloc Native.U32Write[64];
        int index = 0;
        while (index < items.Length)
        {
            if (!BatchTransfers || items[index].Value.Numeric is null)
            {
                items[index++].Value.Apply();
                continue;
            }
            int first = index, count = 0;
            while (index < items.Length && count < batch.Length && items[index].Value.Numeric is int raw)
            {
                batch[count++] = new() { Signal = items[index].Key, Value = unchecked((uint)raw), Action = (int)WriteAction.Deposit };
                index++;
            }
            if (count == 1) items[first].Value.Apply();
            else fixed (Native.U32Write* p = batch) PackedTransport.Check(Native.cs_v1_write_u32_batch(p, (uint)count));
        }
        foreach (var entry in previews) appliedPreviews[entry.Key] = entry.Value;
    }

    internal void DiscardWrites()
    {
        CheckThread();
        writes.Clear();
        writePreviews.Clear();
        appliedPreviews.Clear();
        writeCallback?.Dispose();
        writeCallback = null;
    }

    /// <summary>Releases owned native resources and requests simulator termination.</summary>
    public void Finish()
    {
        CheckThread();
        ReleaseNativeResources();
        Native.gpi_finish();
    }

    internal sealed class Registration : IDisposable
    {
        readonly SimRuntime runtime;
        readonly nint id;
        internal readonly CallbackKind Kind;
        internal readonly Action Action;
        internal readonly Trigger? Trigger;
        internal nint Handle;
        internal Registration(SimRuntime r, nint i, CallbackKind k, Action a, Trigger? trigger)
        {
            runtime = r;
            id = i;
            Kind = k;
            Action = a;
            Trigger = trigger;
        }

        public void Dispose()
        {
            runtime.CheckThread();
            if (Handle == 0)
                return;
            var h = Handle;
            Handle = 0;
            runtime.registrations.Remove(id);
            if (Native.gpi_remove_cb(h) != 0)
                throw new InvalidOperationException("Native callback deregistration failed");
        }
    }

    sealed class SimContext(SimRuntime runtime) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => runtime.Enqueue(() => d(state));
        public override void Send(SendOrPostCallback d, object? state)
        {
            runtime.CheckThread();
            d(state);
        }
    }
}

/// <summary>Unit of simulation time expressed as a base-10 exponent or raw simulator steps.</summary>
public enum TimeUnit
{
    /// <summary>Raw simulator precision steps.</summary>
    Step = 100,
    /// <summary>Seconds (10^0 s).</summary>
    Seconds = 0,
    /// <summary>Milliseconds (10^-3 s).</summary>
    Milliseconds = -3,
    /// <summary>Microseconds (10^-6 s).</summary>
    Microseconds = -6,
    /// <summary>Nanoseconds (10^-9 s).</summary>
    Nanoseconds = -9,
    /// <summary>Picoseconds (10^-12 s).</summary>
    Picoseconds = -12,
    /// <summary>Femtoseconds (10^-15 s).</summary>
    Femtoseconds = -15
}

/// <summary>Rounding policy when converting a physical duration to simulator steps.</summary>
public enum TimeRounding
{
    /// <summary>Throws an exception if the converted value is not an exact integer number of steps.</summary>
    Error,
    /// <summary>Rounds down toward zero.</summary>
    Floor,
    /// <summary>Rounds up to the next whole step.</summary>
    Ceiling,
    /// <summary>Rounds to the nearest step using ties-to-even.</summary>
    Nearest
}
