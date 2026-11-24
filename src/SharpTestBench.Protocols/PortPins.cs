namespace SharpTestBench.Protocols;

/// <summary>Clock abstraction awaited on rising edges by protocol bus functional models.</summary>
public interface IProtocolClock
{
    /// <summary>Wait for the next rising clock edge.</summary>
    Task RisingEdgeAsync(CancellationToken cancellation = default);
    /// <summary>Wait for settled combinational/sequential outputs within the current cycle.</summary>
    Task ReadOnlyAsync(CancellationToken cancellation = default);
}

/// <summary>1-bit signal port abstraction usable with both live HDL signals and virtual unit-test harnesses.</summary>
public interface IBitPin
{
    /// <summary>Read current known logic state (throws on X/Z).</summary>
    bool Read();
    /// <summary>Drive a boolean logic level.</summary>
    void Write(bool value);
}

/// <summary>Fixed-width unsigned vector port abstraction usable with live HDL signals and virtual harnesses.</summary>
/// <typeparam name="W">Compile-time bit width.</typeparam>
public interface IVectorPin<W> where W : struct, IWidth
{
    /// <summary>Read current known unsigned value.</summary>
    UInt<W> Read();
    /// <summary>Drive a fixed-width unsigned value.</summary>
    void Write(UInt<W> value);
}

/// <summary>Adapter bridging a live SharpTestBench <see cref="Signal{W1}"/> clock to <see cref="IProtocolClock"/>.</summary>
public sealed class SignalProtocolClock : IProtocolClock
{
    readonly Signal<W1> clock;

    /// <summary>Wrap a 1-bit HDL clock signal.</summary>
    public SignalProtocolClock(Signal<W1> clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        this.clock = clock;
    }

    /// <inheritdoc />
    public Task RisingEdgeAsync(CancellationToken cancellation = default) => Triggers.RisingEdge(clock).AsTask(cancellation);
    /// <inheritdoc />
    public Task ReadOnlyAsync(CancellationToken cancellation = default) => Triggers.ReadOnly().AsTask(cancellation);
}

/// <summary>Adapter bridging a live <see cref="Signal{W1}"/> to <see cref="IBitPin"/>.</summary>
public sealed class SignalBitPin : IBitPin
{
    readonly Signal<W1> signal;

    /// <summary>Wrap a 1-bit HDL signal.</summary>
    public SignalBitPin(Signal<W1> signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        this.signal = signal;
    }

    /// <inheritdoc />
    public bool Read() => signal.Read().ToUInt().Value != 0;
    /// <inheritdoc />
    public void Write(bool value) => signal.Write(new UInt<W1>(value ? 1 : 0));
}

/// <summary>Adapter bridging a live <see cref="Signal{W}"/> to <see cref="IVectorPin{W}"/>.</summary>
/// <typeparam name="W">Compile-time bit width.</typeparam>
public sealed class SignalVectorPin<W> : IVectorPin<W> where W : struct, IWidth
{
    readonly Signal<W> signal;

    /// <summary>Wrap a typed HDL vector signal.</summary>
    public SignalVectorPin(Signal<W> signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        this.signal = signal;
    }

    /// <inheritdoc />
    public UInt<W> Read() => signal.Read().ToUInt();
    /// <inheritdoc />
    public void Write(UInt<W> value) => signal.Write(value);
}

/// <summary>In-memory 1-bit pin for deterministic simulator-free protocol testing.
/// When attached to a <see cref="VirtualProtocolClock"/>, writes are deferred until all rising-edge readers sample, matching HDL non-blocking deposits.</summary>
public sealed class VirtualBitPin : IBitPin
{
    readonly VirtualProtocolClock? clock;

    /// <summary>Create an immediate-write virtual 1-bit pin, or pass <paramref name="clock"/> for HDL-style deferred deposits.</summary>
    public VirtualBitPin(VirtualProtocolClock? clock = null) => this.clock = clock;

    /// <summary>Current logic value.</summary>
    public bool Value { get; set; }
    /// <inheritdoc />
    public bool Read() => Value;
    /// <inheritdoc />
    public void Write(bool value)
    {
        if (clock is not null && clock.InEdgePhase)
            clock.Defer(() => Value = value);
        else
            Value = value;
    }
}

/// <summary>In-memory fixed-width vector pin for deterministic simulator-free protocol testing.
/// When attached to a <see cref="VirtualProtocolClock"/>, writes are deferred until all rising-edge readers sample, matching HDL non-blocking deposits.</summary>
/// <typeparam name="W">Compile-time bit width.</typeparam>
public sealed class VirtualVectorPin<W> : IVectorPin<W> where W : struct, IWidth
{
    readonly VirtualProtocolClock? clock;

    /// <summary>Create an immediate-write virtual vector pin, or pass <paramref name="clock"/> for HDL-style deferred deposits.</summary>
    public VirtualVectorPin(VirtualProtocolClock? clock = null) => this.clock = clock;

    /// <summary>Current vector value.</summary>
    public UInt<W> Value { get; set; } = new(0);
    /// <inheritdoc />
    public UInt<W> Read() => Value;
    /// <inheritdoc />
    public void Write(UInt<W> value)
    {
        if (clock is not null && clock.InEdgePhase)
            clock.Defer(() => Value = value);
        else
            Value = value;
    }
}

/// <summary>Deterministic software clock driving <see cref="IProtocolClock"/> waiters with HDL-accurate rising-edge sampling followed by deferred deposit commits.</summary>
public sealed class VirtualProtocolClock : IProtocolClock
{
    readonly List<TaskCompletionSource> risingWaiters = [];
    readonly List<TaskCompletionSource> readOnlyWaiters = [];
    readonly Queue<Action> deferredDeposits = new();

    /// <summary>True while rising-edge waiters are actively sampling before deferred deposits commit.</summary>
    internal bool InEdgePhase { get; private set; }

    /// <summary>Total clock cycles stepped so far.</summary>
    public ulong Cycles { get; private set; }

    internal void Defer(Action deposit) => deferredDeposits.Enqueue(deposit);

    /// <summary>Advance one full clock cycle (rising-edge sampling, deferred NBA deposit commit, then read-only settle).</summary>
    /// <param name="onEdge">Optional synchronous DUT model step invoked during the rising-edge phase.</param>
    public void Tick(Action? onEdge = null)
    {
        Cycles++;
        InEdgePhase = true;
        try
        {
            var rising = risingWaiters.ToArray();
            risingWaiters.Clear();
            foreach (var w in rising) w.TrySetResult();
            onEdge?.Invoke();
        }
        finally
        {
            InEdgePhase = false;
        }
        while (deferredDeposits.Count > 0)
            deferredDeposits.Dequeue()();
        var ro = readOnlyWaiters.ToArray();
        readOnlyWaiters.Clear();
        foreach (var w in ro) w.TrySetResult();
    }

    /// <inheritdoc />
    public Task RisingEdgeAsync(CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var tcs = new TaskCompletionSource(TaskCreationOptions.None);
        risingWaiters.Add(tcs);
        if (cancellation.CanBeCanceled)
        {
            var reg = cancellation.Register(static state =>
            {
                var (source, token) = ((TaskCompletionSource, CancellationToken))state!;
                source.TrySetCanceled(token);
            }, (tcs, cancellation));
            _ = tcs.Task.ContinueWith(static (_, state) => ((CancellationTokenRegistration)state!).Dispose(), reg, TaskScheduler.Default);
        }
        return tcs.Task;
    }

    /// <inheritdoc />
    public Task ReadOnlyAsync(CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var tcs = new TaskCompletionSource(TaskCreationOptions.None);
        readOnlyWaiters.Add(tcs);
        if (cancellation.CanBeCanceled)
        {
            var reg = cancellation.Register(static state =>
            {
                var (source, token) = ((TaskCompletionSource, CancellationToken))state!;
                source.TrySetCanceled(token);
            }, (tcs, cancellation));
            _ = tcs.Task.ContinueWith(static (_, state) => ((CancellationTokenRegistration)state!).Dispose(), reg, TaskScheduler.Default);
        }
        return tcs.Task;
    }
}
