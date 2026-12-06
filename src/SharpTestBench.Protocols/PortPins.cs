using System.Numerics;

namespace SharpTestBench.Protocols;

/// <summary>Clock and simulation timing abstraction awaited by protocol bus functional models.</summary>
public interface IProtocolClock
{
    /// <summary>Wait for the next rising clock edge.</summary>
    Task RisingEdgeAsync(CancellationToken cancellation = default);

    /// <summary>Wait for settled combinational/sequential outputs within the current cycle.</summary>
    Task ReadOnlyAsync(CancellationToken cancellation = default);

    /// <summary>Current simulation timestamp in picoseconds, when tracked by the clock backend.</summary>
    ulong CurrentTimePs => 0;

    /// <summary>Wait for the next falling clock edge (defaults to <see cref="RisingEdgeAsync"/> for single-edge mocks).</summary>
    Task FallingEdgeAsync(CancellationToken cancellation = default) => RisingEdgeAsync(cancellation);

    /// <summary>Wait for <paramref name="picoseconds"/> of simulation time (defaults to one clock edge when timed delays are unsupported).</summary>
    Task DelayPsAsync(ulong picoseconds, CancellationToken cancellation = default) => RisingEdgeAsync(cancellation);

    /// <summary>Wait for <paramref name="nanoseconds"/> of simulation time.</summary>
    Task DelayNsAsync(double nanoseconds, CancellationToken cancellation = default)
        => DelayPsAsync((ulong)Math.Max(1.0, Math.Round(nanoseconds * 1000.0)), cancellation);
}

/// <summary>1-bit signal port abstraction usable with live HDL signals, direct models, and virtual harnesses.</summary>
public interface IBitPin
{
    /// <summary>Read current known logic state (throws on X/Z).</summary>
    bool Read();

    /// <summary>Drive a boolean logic level.</summary>
    void Write(bool value);
}

/// <summary>Fixed-width unsigned vector port abstraction usable with live HDL signals, direct models, and virtual harnesses.</summary>
/// <typeparam name="W">Compile-time bit width.</typeparam>
public interface IVectorPin<W> where W : struct, IWidth
{
    /// <summary>Read current known unsigned value.</summary>
    UInt<W> Read();

    /// <summary>Drive a fixed-width unsigned value.</summary>
    void Write(UInt<W> value);
}

/// <summary>Arbitrary-width unsigned vector port abstraction supporting 1..4096+ bit buses across live HDL, DirectSim, and virtual harnesses.</summary>
public interface IWideVectorPin
{
    /// <summary>Declared bit width of this vector pin.</summary>
    int Width { get; }

    /// <summary>Reads current known unsigned value as a non-negative <see cref="BigInteger"/>.</summary>
    BigInteger ReadBigInt();

    /// <summary>Drives an unsigned <see cref="BigInteger"/> value masked to <see cref="Width"/> bits.</summary>
    void WriteBigInt(BigInteger value);

    /// <summary>Reads the least-significant 64 bits of the current value.</summary>
    ulong ReadUInt64() => (ulong)(ReadBigInt() & ulong.MaxValue);

    /// <summary>Writes an unsigned 64-bit integer value to this pin.</summary>
    void WriteUInt64(ulong value) => WriteBigInt(new BigInteger(value));

    /// <summary>Reads little-endian bytes of the current pin value into <paramref name="destination"/>.</summary>
    void ReadBytes(Span<byte> destination)
    {
        destination.Clear();
        BigInteger val = ReadBigInt();
        int byteCount = (Width + 7) / 8;
        byte[] raw = val.ToByteArray(isUnsigned: true, isBigEndian: false);
        int copy = Math.Min(destination.Length, Math.Min(byteCount, raw.Length));
        raw.AsSpan(0, copy).CopyTo(destination);
    }

    /// <summary>Writes little-endian bytes from <paramref name="source"/> to this pin.</summary>
    void WriteBytes(ReadOnlySpan<byte> source)
        => WriteBigInt(new BigInteger(source, isUnsigned: true, isBigEndian: false));
}

/// <summary>Adapter bridging a live SharpTestBench <see cref="Signal{W1}"/> clock to <see cref="IProtocolClock"/>.</summary>
public sealed class SignalProtocolClock : IProtocolClock
{
    readonly Signal clock;
    readonly SimRuntime? runtime;

    /// <summary>Wrap a 1-bit HDL clock signal.</summary>
    public SignalProtocolClock(Signal<W1> clock) : this((Signal)clock, null) { }

    /// <summary>Wrap a 1-bit HDL clock signal together with its owning <see cref="SimRuntime"/> for timestamp queries.</summary>
    public SignalProtocolClock(Signal<W1> clock, SimRuntime? runtime) : this((Signal)clock, runtime) { }

    SignalProtocolClock(Signal clock, SimRuntime? runtime)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (clock.Width != 1) throw new ArgumentException($"Clock signal '{clock.Name}' must be 1 bit (was {clock.Width}).", nameof(clock));
        this.clock = clock;
        this.runtime = runtime;
    }

    /// <summary>Creates a <see cref="SignalProtocolClock"/> from a dynamic-width 1-bit <see cref="Signal"/>.</summary>
    public static SignalProtocolClock FromSignal(Signal clock, SimRuntime? runtime = null) => new(clock, runtime);

    /// <inheritdoc />
    public ulong CurrentTimePs
    {
        get
        {
            if (runtime is null) return 0;
            ulong now = runtime.Now;
            int shift = 12 + runtime.Precision;
            if (shift == 0) return now;
            if (shift > 0)
            {
                ulong factor = 1;
                for (int i = 0; i < shift; i++) factor *= 10;
                return now * factor;
            }
            ulong div = 1;
            for (int i = 0; i < -shift; i++) div *= 10;
            return now / div;
        }
    }

    /// <inheritdoc />
    public Task RisingEdgeAsync(CancellationToken cancellation = default) => Triggers.RisingEdge(clock).AsTask(cancellation);

    /// <inheritdoc />
    public Task FallingEdgeAsync(CancellationToken cancellation = default) => Triggers.FallingEdge(clock).AsTask(cancellation);

    /// <inheritdoc />
    public Task ReadOnlyAsync(CancellationToken cancellation = default) => Triggers.ReadOnly().AsTask(cancellation);

    /// <inheritdoc />
    public Task DelayPsAsync(ulong picoseconds, CancellationToken cancellation = default)
    {
        if (picoseconds == 0)
        {
            cancellation.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
        return Triggers.Timer((decimal)picoseconds, TimeUnit.Picoseconds, TimeRounding.Nearest).AsTask(cancellation);
    }
}

/// <summary>Adapter bridging a live <see cref="Signal{W1}"/> (or dynamic 1-bit <see cref="Signal"/>) to <see cref="IBitPin"/>.</summary>
public sealed class SignalBitPin : IBitPin
{
    readonly Signal signal;

    /// <summary>Wrap a 1-bit HDL signal.</summary>
    public SignalBitPin(Signal<W1> signal) : this((Signal)signal) { }

    SignalBitPin(Signal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        if (signal.Width != 1) throw new ArgumentException($"Signal '{signal.Name}' must be 1 bit (was {signal.Width}).", nameof(signal));
        this.signal = signal;
    }

    /// <summary>Wraps a dynamic-width 1-bit <see cref="Signal"/> as an <see cref="IBitPin"/>.</summary>
    public static SignalBitPin FromSignal(Signal signal) => new(signal);

    /// <inheritdoc />
    public bool Read() => signal.ReadBit();

    /// <inheritdoc />
    public void Write(bool value) => signal.WriteBit(value);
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

/// <summary>Adapter bridging an arbitrary-width live <see cref="Signal"/> to <see cref="IWideVectorPin"/>.</summary>
public sealed class SignalWidePin : IWideVectorPin
{
    readonly Signal signal;
    readonly BigInteger mask;

    /// <summary>Wraps a live HDL <see cref="Signal"/> of any bit width.</summary>
    public SignalWidePin(Signal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        this.signal = signal;
        Width = signal.Width;
        mask = (BigInteger.One << Width) - 1;
    }

    /// <inheritdoc />
    public int Width { get; }

    /// <inheritdoc />
    public BigInteger ReadBigInt()
    {
        string bits = signal.ReadBits();
        return ParseBinaryString(bits, signal.Name);
    }

    /// <inheritdoc />
    public void WriteBigInt(BigInteger value)
    {
        BigInteger masked = value & mask;
        if (Width == 1)
        {
            signal.WriteBit(!masked.IsZero);
            return;
        }
        signal.WriteBits(FormatBinaryString(masked, Width));
    }

    internal static BigInteger ParseBinaryString(string bits, string signalName)
    {
        BigInteger acc = BigInteger.Zero;
        for (int i = 0; i < bits.Length; i++)
        {
            char c = bits[i];
            acc <<= 1;
            if (c == '1') acc |= BigInteger.One;
            else if (c != '0') throw new InvalidOperationException($"Signal '{signalName}' contains non-binary bit '{c}'.");
        }
        return acc;
    }

    internal static string FormatBinaryString(BigInteger value, int width)
    {
        Span<char> buf = width <= 512 ? stackalloc char[width] : new char[width];
        BigInteger v = value;
        for (int i = width - 1; i >= 0; i--)
        {
            buf[i] = (v & BigInteger.One).IsZero ? '0' : '1';
            v >>= 1;
        }
        return new string(buf);
    }
}

/// <summary>Adapts a compile-time width-checked <see cref="IVectorPin{W}"/> to <see cref="IWideVectorPin"/>.</summary>
/// <typeparam name="W">Compile-time bit width.</typeparam>
public sealed class TypedVectorAsWidePin<W> : IWideVectorPin where W : struct, IWidth
{
    readonly IVectorPin<W> inner;

    /// <summary>Wraps <paramref name="inner"/> as an <see cref="IWideVectorPin"/>.</summary>
    public TypedVectorAsWidePin(IVectorPin<W> inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        this.inner = inner;
    }

    /// <inheritdoc />
    public int Width => UInt<W>.Bits;

    /// <inheritdoc />
    public BigInteger ReadBigInt() => inner.Read().Value;

    /// <inheritdoc />
    public void WriteBigInt(BigInteger value) => inner.Write(UInt<W>.Wrap(value));
}

/// <summary>In-memory 1-bit pin for deterministic simulator-free protocol testing.
/// When attached to a <see cref="VirtualProtocolClock"/>, writes are deferred until all edge readers sample, matching HDL non-blocking deposits.</summary>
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
/// When attached to a <see cref="VirtualProtocolClock"/>, writes are deferred until all edge readers sample, matching HDL non-blocking deposits.</summary>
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

/// <summary>In-memory arbitrary-width vector pin supporting 1..4096+ bits with optional deferred clock deposits.</summary>
public sealed class VirtualWidePin : IWideVectorPin
{
    readonly VirtualProtocolClock? clock;
    readonly BigInteger mask;

    /// <summary>Creates a virtual wide vector pin of <paramref name="width"/> bits.</summary>
    public VirtualWidePin(int width, VirtualProtocolClock? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        Width = width;
        this.clock = clock;
        mask = (BigInteger.One << width) - 1;
    }

    /// <inheritdoc />
    public int Width { get; }

    /// <summary>Current masked unsigned value.</summary>
    public BigInteger Value { get; set; } = BigInteger.Zero;

    /// <inheritdoc />
    public BigInteger ReadBigInt() => Value & mask;

    /// <inheritdoc />
    public void WriteBigInt(BigInteger value)
    {
        BigInteger masked = value & mask;
        if (clock is not null && clock.InEdgePhase)
            clock.Defer(() => Value = masked);
        else
            Value = masked;
    }
}

/// <summary>Open-drain wired-AND virtual net shared by multiple drivers (e.g. I2C SDA/SCL clock stretching or CAN bus).</summary>
public sealed class VirtualOpenDrainNet : IBitPin
{
    readonly VirtualProtocolClock? clock;
    readonly List<DriverPin> drivers = [];

    /// <summary>Creates an open-drain wired-AND net optionally bound to <paramref name="clock"/> for deferred edge updates.</summary>
    public VirtualOpenDrainNet(VirtualProtocolClock? clock = null) => this.clock = clock;

    /// <summary>Resolved wired-AND logic level: <see langword="false"/> when any driver pulls low, otherwise <see langword="true"/>.</summary>
    public bool Value
    {
        get
        {
            for (int i = 0; i < drivers.Count; i++)
                if (!drivers[i].DrivenValue) return false;
            return true;
        }
    }

    /// <summary>Creates a driver endpoint connected to this open-drain net.</summary>
    public IBitPin CreateDriver(bool initialReleasedHigh = true)
    {
        var d = new DriverPin(this, initialReleasedHigh);
        drivers.Add(d);
        return d;
    }

    /// <inheritdoc />
    public bool Read() => Value;

    /// <inheritdoc />
    void IBitPin.Write(bool value) => throw new InvalidOperationException("Write through a driver returned by CreateDriver().");

    sealed class DriverPin(VirtualOpenDrainNet net, bool initial) : IBitPin
    {
        internal bool DrivenValue = initial;

        public bool Read() => net.Value;

        public void Write(bool value)
        {
            if (net.clock is not null && net.clock.InEdgePhase)
                net.clock.Defer(() => DrivenValue = value);
            else
                DrivenValue = value;
        }
    }
}

/// <summary>Driver handle for a <see cref="VirtualTriStateNet"/> exposing independent output enable and bidirectional read/write access.</summary>
public sealed class VirtualTriStateDriver : IBitPin, IWideVectorPin
{
    readonly VirtualTriStateNet net;
    internal BigInteger LatchValue;
    internal bool Enabled;

    internal VirtualTriStateDriver(VirtualTriStateNet net, bool initialEnable)
    {
        this.net = net;
        Enabled = initialEnable;
    }

    /// <summary>Controls whether this driver actively drives the shared tristate net.</summary>
    public bool DriveEnabled
    {
        get => Enabled;
        set
        {
            if (net.Clock is not null && net.Clock.InEdgePhase)
                net.Clock.Defer(() => Enabled = value);
            else
                Enabled = value;
        }
    }

    /// <inheritdoc />
    public int Width => net.Width;

    /// <inheritdoc />
    public bool Read() => !net.ReadBigInt().IsZero;

    /// <inheritdoc />
    public void Write(bool value) => WriteBigInt(value ? BigInteger.One : BigInteger.Zero);

    /// <inheritdoc />
    public BigInteger ReadBigInt() => net.ReadBigInt();

    /// <inheritdoc />
    public void WriteBigInt(BigInteger value)
    {
        BigInteger masked = value & net.Mask;
        if (net.Clock is not null && net.Clock.InEdgePhase)
            net.Clock.Defer(() => LatchValue = masked);
        else
            LatchValue = masked;
    }
}

/// <summary>1-bit or multi-bit virtual tristate bus shared by multiple <see cref="VirtualTriStateDriver"/> endpoints (for MDIO, QSPI, SRAM/DDR/HyperBus DQ).</summary>
public sealed class VirtualTriStateNet : IBitPin, IWideVectorPin
{
    readonly List<VirtualTriStateDriver> drivers = [];
    internal readonly VirtualProtocolClock? Clock;
    internal readonly BigInteger Mask;

    /// <summary>Creates a tristate net of <paramref name="width"/> bits with an optional pull-up/pull-down idle value.</summary>
    public VirtualTriStateNet(int width = 1, VirtualProtocolClock? clock = null, BigInteger? pullValue = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        Width = width;
        Clock = clock;
        Mask = (BigInteger.One << width) - 1;
        DefaultIdleValue = (pullValue ?? BigInteger.Zero) & Mask;
    }

    /// <inheritdoc />
    public int Width { get; }

    /// <summary>Idle value observed when no driver has <see cref="VirtualTriStateDriver.DriveEnabled"/> set.</summary>
    public BigInteger DefaultIdleValue { get; set; }

    /// <summary>True when at least one driver is currently enabled.</summary>
    public bool HasActiveDriver => ActiveDriverCount > 0;

    /// <summary>Number of currently enabled drivers.</summary>
    public int ActiveDriverCount
    {
        get
        {
            int c = 0;
            for (int i = 0; i < drivers.Count; i++)
                if (drivers[i].Enabled) c++;
            return c;
        }
    }

    /// <summary>True if more than one driver is simultaneously enabled with conflicting values.</summary>
    public bool HasContention
    {
        get
        {
            bool seen = false;
            BigInteger first = BigInteger.Zero;
            for (int i = 0; i < drivers.Count; i++)
            {
                if (!drivers[i].Enabled) continue;
                if (!seen) { first = drivers[i].LatchValue; seen = true; }
                else if (drivers[i].LatchValue != first) return true;
            }
            return false;
        }
    }

    /// <summary>Creates a new driver connected to this tristate bus.</summary>
    public VirtualTriStateDriver CreateDriver(bool initialEnable = false)
    {
        var d = new VirtualTriStateDriver(this, initialEnable);
        drivers.Add(d);
        return d;
    }

    /// <inheritdoc />
    public BigInteger ReadBigInt()
    {
        BigInteger? driven = null;
        for (int i = 0; i < drivers.Count; i++)
        {
            if (!drivers[i].Enabled) continue;
            if (driven is not null && driven.Value != drivers[i].LatchValue)
                throw new InvalidOperationException("Tristate bus contention detected across active drivers.");
            driven = drivers[i].LatchValue;
        }
        return driven ?? DefaultIdleValue;
    }

    /// <inheritdoc />
    public bool Read() => !ReadBigInt().IsZero;

    /// <inheritdoc />
    void IBitPin.Write(bool value) => throw new InvalidOperationException("Write through a driver returned by CreateDriver().");

    /// <inheritdoc />
    void IWideVectorPin.WriteBigInt(BigInteger value) => throw new InvalidOperationException("Write through a driver returned by CreateDriver().");
}

/// <summary>Deterministic software clock driving <see cref="IProtocolClock"/> waiters with HDL-accurate edge sampling, deferred deposits, and discrete-time timers.</summary>
public sealed class VirtualProtocolClock : IProtocolClock
{
    readonly object sync = new();
    readonly List<TaskCompletionSource> risingWaiters = [];
    readonly List<TaskCompletionSource> fallingWaiters = [];
    readonly List<TaskCompletionSource> readOnlyWaiters = [];
    readonly Queue<Action> deferredDeposits = new();
    readonly List<(ulong WakeTimePs, TaskCompletionSource Tcs)> timers = [];

    /// <summary>Creates a software protocol clock with an optional half-period in picoseconds (default 5 ns = 100 MHz).</summary>
    public VirtualProtocolClock(ulong halfPeriodPs = 5_000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(halfPeriodPs, 1UL);
        HalfPeriodPs = halfPeriodPs;
    }

    /// <summary>Configured half-period in picoseconds.</summary>
    public ulong HalfPeriodPs { get; }

    /// <summary>True while edge waiters are actively sampling before deferred deposits commit.</summary>
    internal bool InEdgePhase { get; private set; }

    /// <summary>Total clock cycles stepped so far.</summary>
    public ulong Cycles { get; private set; }

    /// <inheritdoc />
    public ulong CurrentTimePs { get; private set; }

    /// <summary>Current logical state of the simulated clock.</summary>
    public bool IsClockHigh { get; private set; }

    internal void Defer(Action deposit)
    {
        lock (sync) deferredDeposits.Enqueue(deposit);
    }

    /// <summary>Advance one full clock cycle (rising-edge sampling, deferred NBA deposit commit, read-only settle, and timer advance).</summary>
    /// <param name="onEdge">Optional synchronous DUT model step invoked during the rising-edge phase.</param>
    public void Tick(Action? onEdge = null)
    {
        Cycles++;
        IsClockHigh = true;
        StepEdgeWaiters(risingWaiters, onEdge);
        IsClockHigh = false;
        AdvanceTimePs(HalfPeriodPs * 2);
    }

    /// <summary>Advance through one rising clock half-cycle (sets clock high, wakes rising waiters, commits deposits, and advances by <see cref="HalfPeriodPs"/>).</summary>
    public void TickRising(Action? onEdge = null)
    {
        Cycles++;
        IsClockHigh = true;
        StepEdgeWaiters(risingWaiters, onEdge);
        AdvanceTimePs(HalfPeriodPs);
    }

    /// <summary>Advance through one falling clock half-cycle (sets clock low, wakes falling waiters, commits deposits, and advances by <see cref="HalfPeriodPs"/>).</summary>
    public void TickFalling(Action? onEdge = null)
    {
        IsClockHigh = false;
        StepEdgeWaiters(fallingWaiters, onEdge);
        AdvanceTimePs(HalfPeriodPs);
    }

    /// <summary>Advance one half-cycle, alternating between <see cref="TickRising"/> and <see cref="TickFalling"/>.</summary>
    public void TickHalfCycle(Action? onEdge = null)
    {
        if (!IsClockHigh) TickRising(onEdge);
        else TickFalling(onEdge);
    }

    /// <summary>Advances discrete simulation time by <paramref name="deltaPs"/> picoseconds and fires any due delay timers in chronological order.</summary>
    public void AdvanceTimePs(ulong deltaPs)
    {
        ulong target = checked(CurrentTimePs + deltaPs);
        while (true)
        {
            List<TaskCompletionSource>? due = null;
            ulong nextTime = target;
            lock (sync)
            {
                ulong earliest = ulong.MaxValue;
                for (int i = 0; i < timers.Count; i++)
                {
                    if (timers[i].WakeTimePs <= target && timers[i].WakeTimePs < earliest)
                        earliest = timers[i].WakeTimePs;
                }
                if (earliest == ulong.MaxValue)
                {
                    CurrentTimePs = target;
                    break;
                }
                nextTime = earliest;
                due = [];
                for (int i = timers.Count - 1; i >= 0; i--)
                {
                    if (timers[i].WakeTimePs <= nextTime)
                    {
                        due.Add(timers[i].Tcs);
                        timers.RemoveAt(i);
                    }
                }
                CurrentTimePs = Math.Max(CurrentTimePs, nextTime);
            }
            for (int i = due.Count - 1; i >= 0; i--)
                due[i].TrySetResult();
        }
    }

    /// <summary>Advances simulation time directly to the next scheduled timed delay and fires it; returns false when no timers are pending.</summary>
    public bool AdvanceToNextEvent()
    {
        List<TaskCompletionSource> due;
        ulong nextTime;
        lock (sync)
        {
            if (timers.Count == 0) return false;
            nextTime = timers[0].WakeTimePs;
            for (int i = 1; i < timers.Count; i++)
                if (timers[i].WakeTimePs < nextTime) nextTime = timers[i].WakeTimePs;
            due = [];
            for (int i = timers.Count - 1; i >= 0; i--)
            {
                if (timers[i].WakeTimePs == nextTime)
                {
                    due.Add(timers[i].Tcs);
                    timers.RemoveAt(i);
                }
            }
            CurrentTimePs = Math.Max(CurrentTimePs, nextTime);
        }
        for (int i = due.Count - 1; i >= 0; i--)
            due[i].TrySetResult();
        return true;
    }

    void StepEdgeWaiters(List<TaskCompletionSource> waiterList, Action? onEdge)
    {
        InEdgePhase = true;
        try
        {
            TaskCompletionSource[] waiters;
            lock (sync)
            {
                waiters = waiterList.ToArray();
                waiterList.Clear();
            }
            foreach (var w in waiters) w.TrySetResult();
            onEdge?.Invoke();
        }
        finally
        {
            InEdgePhase = false;
        }
        FlushDepositsAndReadOnly();
    }

    void FlushDepositsAndReadOnly()
    {
        while (true)
        {
            Action? deposit = null;
            lock (sync)
            {
                if (deferredDeposits.Count > 0)
                    deposit = deferredDeposits.Dequeue();
            }
            if (deposit is null) break;
            deposit();
        }
        TaskCompletionSource[] ro;
        lock (sync)
        {
            ro = readOnlyWaiters.ToArray();
            readOnlyWaiters.Clear();
        }
        foreach (var w in ro) w.TrySetResult();
    }

    /// <inheritdoc />
    public Task RisingEdgeAsync(CancellationToken cancellation = default) => EnqueueWaiter(risingWaiters, cancellation);

    /// <inheritdoc />
    public Task FallingEdgeAsync(CancellationToken cancellation = default) => EnqueueWaiter(fallingWaiters, cancellation);

    /// <inheritdoc />
    public Task ReadOnlyAsync(CancellationToken cancellation = default) => EnqueueWaiter(readOnlyWaiters, cancellation);

    /// <inheritdoc />
    public Task DelayPsAsync(ulong picoseconds, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (picoseconds == 0) return Task.CompletedTask;
        var tcs = new TaskCompletionSource(TaskCreationOptions.None);
        lock (sync) timers.Add((checked(CurrentTimePs + picoseconds), tcs));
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

    Task EnqueueWaiter(List<TaskCompletionSource> list, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var tcs = new TaskCompletionSource(TaskCreationOptions.None);
        lock (sync) list.Add(tcs);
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

/// <summary>Adapter bridging a <see cref="DirectSimSession"/> 1-bit clock port to <see cref="IProtocolClock"/> with HDL-accurate edge sampling and deferred writes.</summary>
public sealed class DirectProtocolClock : IProtocolClock
{
    readonly DirectSimSession session;
    readonly DirectPort<W1> clockPort;
    readonly List<TaskCompletionSource> risingWaiters = [];
    readonly List<TaskCompletionSource> fallingWaiters = [];
    readonly List<TaskCompletionSource> readOnlyWaiters = [];
    readonly Queue<Action> deferredWrites = new();

    /// <summary>Creates a direct protocol clock driving <paramref name="clockPort"/> on <paramref name="session"/>.</summary>
    public DirectProtocolClock(DirectSimSession session, DirectPort<W1> clockPort, ulong halfPeriodPs = 5_000)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clockPort);
        ArgumentOutOfRangeException.ThrowIfLessThan(halfPeriodPs, 1UL);
        this.session = session;
        this.clockPort = clockPort;
        HalfPeriodPs = halfPeriodPs;
    }

    /// <summary>Underlying <see cref="DirectSimSession"/>.</summary>
    public DirectSimSession Session => session;

    /// <summary>Configured half-period in simulator time units.</summary>
    public ulong HalfPeriodPs { get; }

    /// <summary>Total clock cycles stepped.</summary>
    public ulong Cycles { get; private set; }

    internal bool InEdgePhase { get; private set; }

    /// <inheritdoc />
    public ulong CurrentTimePs => session.Time;

    internal void Defer(Action write) => deferredWrites.Enqueue(write);

    /// <summary>Executes one full clock cycle (rising phase, DUT sequential eval, deferred deposit commit, and falling phase).</summary>
    public void StepCycle()
    {
        StepRising();
        StepFalling();
    }

    /// <summary>Executes the rising-edge half cycle with pre-edge combinational settle, waiter sampling, DUT posedge eval, and deferred write commit.</summary>
    public void StepRising()
    {
        Cycles++;
        session.Eval();
        WakeEdge(risingWaiters);
        clockPort.Write(new UInt<W1>(1));
        session.Model.TimeInc(HalfPeriodPs);
        session.Eval();
        FlushDeferred();
        session.Eval();
        WakeWaiters(readOnlyWaiters);
    }

    /// <summary>Executes the falling-edge half cycle.</summary>
    public void StepFalling()
    {
        clockPort.Write(new UInt<W1>(0));
        session.Model.TimeInc(HalfPeriodPs);
        session.Eval();
        WakeEdge(fallingWaiters);
        FlushDeferred();
        session.Eval();
        WakeWaiters(readOnlyWaiters);
    }

    /// <summary>Advances one half-cycle (rising if currently low, otherwise falling).</summary>
    public void StepHalfCycle()
    {
        if ((session.Model.GetSignal(clockPort.SignalId).Value & 1UL) == 0) StepRising();
        else StepFalling();
    }

    /// <summary>Pumps clock cycles until <paramref name="operation"/> finishes or <paramref name="maxCycles"/> is reached.</summary>
    public async Task<T> RunUntilAsync<T>(Task<T> operation, int maxCycles = 10_000)
    {
        ArgumentNullException.ThrowIfNull(operation);
        for (int i = 0; i < maxCycles && !operation.IsCompleted; i++)
        {
            StepCycle();
            await Task.Yield();
        }
        return await operation;
    }

    /// <summary>Pumps clock cycles until <paramref name="operation"/> finishes or <paramref name="maxCycles"/> is reached.</summary>
    public async Task RunUntilAsync(Task operation, int maxCycles = 10_000)
    {
        ArgumentNullException.ThrowIfNull(operation);
        for (int i = 0; i < maxCycles && !operation.IsCompleted; i++)
        {
            StepCycle();
            await Task.Yield();
        }
        await operation;
    }

    void WakeEdge(List<TaskCompletionSource> list)
    {
        InEdgePhase = true;
        try
        {
            WakeWaiters(list);
        }
        finally
        {
            InEdgePhase = false;
        }
    }

    static void WakeWaiters(List<TaskCompletionSource> list)
    {
        var items = list.ToArray();
        list.Clear();
        foreach (var w in items) w.TrySetResult();
    }

    void FlushDeferred()
    {
        while (deferredWrites.Count > 0)
            deferredWrites.Dequeue()();
    }

    /// <inheritdoc />
    public Task RisingEdgeAsync(CancellationToken cancellation = default) => Enqueue(risingWaiters, cancellation);

    /// <inheritdoc />
    public Task FallingEdgeAsync(CancellationToken cancellation = default) => Enqueue(fallingWaiters, cancellation);

    /// <inheritdoc />
    public Task ReadOnlyAsync(CancellationToken cancellation = default) => Enqueue(readOnlyWaiters, cancellation);

    /// <inheritdoc />
    public async Task DelayPsAsync(ulong picoseconds, CancellationToken cancellation = default)
    {
        ulong target = CurrentTimePs + picoseconds;
        while (CurrentTimePs < target)
            await RisingEdgeAsync(cancellation);
    }

    static Task Enqueue(List<TaskCompletionSource> list, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var tcs = new TaskCompletionSource(TaskCreationOptions.None);
        list.Add(tcs);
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

/// <summary>Adapts a 1-bit <see cref="DirectPort{W1}"/> to <see cref="IBitPin"/>.</summary>
public sealed class DirectBitPin : IBitPin
{
    readonly DirectSimSession session;
    readonly int signalId;
    readonly DirectProtocolClock? clock;

    /// <summary>Wraps a 1-bit <see cref="DirectPort{W1}"/> as an <see cref="IBitPin"/>.</summary>
    public DirectBitPin(DirectSimSession session, DirectPort<W1> port, DirectProtocolClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(port);
        this.session = session;
        signalId = port.SignalId;
        this.clock = clock;
    }

    /// <inheritdoc />
    public bool Read()
    {
        var w = session.Model.GetSignal(signalId);
        if (!w.IsKnown) throw new InvalidOperationException($"Signal '{session.Model.Signals[signalId].Name}' contains X/Z.");
        return (w.Value & 1UL) != 0;
    }

    /// <inheritdoc />
    public void Write(bool value)
    {
        var word = DirectWord64.FromUInt64(value ? 1UL : 0UL, 1);
        if (clock is not null && clock.InEdgePhase) clock.Defer(() => session.Model.PutSignal(signalId, word));
        else session.Model.PutSignal(signalId, word);
    }
}

/// <summary>Adapts a typed <see cref="DirectPort{W}"/> to <see cref="IVectorPin{W}"/>.</summary>
/// <typeparam name="W">Compile-time bit width (1..64).</typeparam>
public sealed class DirectVectorPin<W> : IVectorPin<W> where W : struct, IWidth
{
    readonly DirectPort<W> port;
    readonly DirectProtocolClock? clock;

    /// <summary>Wraps <paramref name="port"/> as an <see cref="IVectorPin{W}"/>.</summary>
    public DirectVectorPin(DirectPort<W> port, DirectProtocolClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(port);
        this.port = port;
        this.clock = clock;
    }

    /// <inheritdoc />
    public UInt<W> Read() => port.ReadUInt();

    /// <inheritdoc />
    public void Write(UInt<W> value)
    {
        if (clock is not null && clock.InEdgePhase) clock.Defer(() => port.Write(value));
        else port.Write(value);
    }
}

/// <summary>Adapts a <see cref="DirectSimSession"/> signal (1..64 bits) to <see cref="IWideVectorPin"/>.</summary>
public sealed class DirectWidePin : IWideVectorPin
{
    readonly DirectSimSession session;
    readonly DirectSignalInfo info;
    readonly DirectProtocolClock? clock;

    /// <summary>Wraps signal <paramref name="signalName"/> on <paramref name="session"/> as an <see cref="IWideVectorPin"/>.</summary>
    public DirectWidePin(DirectSimSession session, string signalName, DirectProtocolClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(signalName);
        int id = session.Model.SignalByName(signalName);
        if (id < 0 || id >= session.Model.Signals.Count)
            throw new KeyNotFoundException($"Signal '{signalName}' not found on direct model '{session.Model.ModelName}'.");
        this.session = session;
        info = session.Model.Signals[id];
        this.clock = clock;
    }

    /// <summary>Wraps a signal by <see cref="DirectSignalInfo"/> on <paramref name="session"/>.</summary>
    public DirectWidePin(DirectSimSession session, DirectSignalInfo info, DirectProtocolClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        this.session = session;
        this.info = info;
        this.clock = clock;
    }

    /// <inheritdoc />
    public int Width => info.Width;

    /// <inheritdoc />
    public BigInteger ReadBigInt()
    {
        var w = session.Model.GetSignal(info.Id);
        if (!w.IsKnown) throw new InvalidOperationException($"Signal '{info.Name}' contains X/Z.");
        return new BigInteger(w.Value & w.Mask);
    }

    /// <inheritdoc />
    public void WriteBigInt(BigInteger value)
    {
        ulong mask = info.Width >= 64 ? ulong.MaxValue : (1UL << info.Width) - 1UL;
        var word = DirectWord64.FromUInt64((ulong)(value & mask), Math.Clamp(info.Width, 1, 64));
        if (clock is not null && clock.InEdgePhase) clock.Defer(() => session.Model.PutSignal(info.Id, word));
        else session.Model.PutSignal(info.Id, word);
    }
}

/// <summary>Configurable pause/stall generator used by masters, slaves, sources, sinks, and memory models to insert wait states or idle bubbles.</summary>
public abstract class PauseGenerator
{
    /// <summary>Returns true when the interface should pause/stall on <paramref name="cycle"/>.</summary>
    public abstract bool ShouldPause(ulong cycle);

    /// <summary>Never pauses or inserts wait states.</summary>
    public static PauseGenerator Never { get; } = new NeverPauseGenerator();

    /// <summary>Alternates between <paramref name="activeCycles"/> active cycles and <paramref name="pauseCycles"/> paused cycles.</summary>
    public static PauseGenerator Periodic(int activeCycles, int pauseCycles) => new PeriodicPauseGenerator(activeCycles, pauseCycles);

    /// <summary>Randomly pauses with probability <paramref name="pausePercent"/>% using <paramref name="random"/>.</summary>
    public static PauseGenerator Random(SimRandom random, int pausePercent) => new RandomPauseGenerator(random, pausePercent);

    /// <summary>Uses an explicit boolean schedule (repeating when exhausted if <paramref name="repeat"/> is true).</summary>
    public static PauseGenerator FromSequence(IEnumerable<bool> pattern, bool repeat = true) => new SequencePauseGenerator(pattern, repeat);

    /// <summary>Delegates pause decisions to a custom cycle predicate.</summary>
    public static PauseGenerator FromFunc(Func<ulong, bool> predicate) => new FuncPauseGenerator(predicate);

    sealed class NeverPauseGenerator : PauseGenerator
    {
        public override bool ShouldPause(ulong cycle) => false;
    }

    sealed class PeriodicPauseGenerator : PauseGenerator
    {
        readonly int active;
        readonly int period;
        public PeriodicPauseGenerator(int activeCycles, int pauseCycles)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(activeCycles, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(pauseCycles, 0);
            active = activeCycles;
            period = activeCycles + pauseCycles;
        }
        public override bool ShouldPause(ulong cycle) => (int)(cycle % (ulong)period) >= active;
    }

    sealed class RandomPauseGenerator : PauseGenerator
    {
        readonly SimRandom rng;
        readonly int pct;
        public RandomPauseGenerator(SimRandom random, int pausePercent)
        {
            ArgumentNullException.ThrowIfNull(random);
            if (pausePercent is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(pausePercent));
            rng = random;
            pct = pausePercent;
        }
        public override bool ShouldPause(ulong cycle) => pct > 0 && (pct == 100 || rng.Next(100) < pct);
    }

    sealed class SequencePauseGenerator : PauseGenerator
    {
        readonly bool[] pattern;
        readonly bool repeat;
        public SequencePauseGenerator(IEnumerable<bool> pattern, bool repeat)
        {
            ArgumentNullException.ThrowIfNull(pattern);
            this.pattern = pattern.ToArray();
            this.repeat = repeat;
        }
        public override bool ShouldPause(ulong cycle)
        {
            if (pattern.Length == 0) return false;
            if (cycle < (ulong)pattern.Length) return pattern[(int)cycle];
            return repeat && pattern[(int)(cycle % (ulong)pattern.Length)];
        }
    }

    sealed class FuncPauseGenerator(Func<ulong, bool> predicate) : PauseGenerator
    {
        readonly Func<ulong, bool> pred = predicate ?? throw new ArgumentNullException(nameof(predicate));
        public override bool ShouldPause(ulong cycle) => pred(cycle);
    }
}

/// <summary>Resolves named signal pins from an HDL scope, direct simulation session, or virtual test harness for bus auto-wiring (<c>FromPrefix</c>).</summary>
public interface IPinResolver
{
    /// <summary>Attempts to resolve a 1-bit pin named <paramref name="name"/>.</summary>
    bool TryResolveBit(string name, out IBitPin? pin);

    /// <summary>Attempts to resolve an arbitrary-width vector pin named <paramref name="name"/>.</summary>
    bool TryResolveWide(string name, out IWideVectorPin? pin);
}

/// <summary>Resolves pins dynamically from a live <see cref="HdlObject"/> scope (case-insensitive child matching).</summary>
public sealed class HdlPinResolver : IPinResolver
{
    readonly HdlObject scope;
    readonly Dictionary<string, HdlObject> children = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Creates a pin resolver over <paramref name="scope"/>.</summary>
    public HdlPinResolver(HdlObject scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        this.scope = scope;
        foreach (var child in scope.Children())
            children.TryAdd(child.Name, child);
    }

    /// <inheritdoc />
    public bool TryResolveBit(string name, out IBitPin? pin)
    {
        if (TryGetSignal(name, out var sig) && sig!.Width == 1)
        {
            pin = SignalBitPin.FromSignal(sig);
            return true;
        }
        pin = null;
        return false;
    }

    /// <inheritdoc />
    public bool TryResolveWide(string name, out IWideVectorPin? pin)
    {
        if (TryGetSignal(name, out var sig))
        {
            pin = new SignalWidePin(sig!);
            return true;
        }
        pin = null;
        return false;
    }

    bool TryGetSignal(string name, out Signal? signal)
    {
        if (!children.TryGetValue(name, out var obj))
        {
            try { obj = scope.Child(name); children[name] = obj; }
            catch (KeyNotFoundException) { signal = null; return false; }
        }
        if (obj.Kind is ObjectKind.Logic or ObjectKind.LogicArray or ObjectKind.Integer or ObjectKind.Enum or ObjectKind.Packed)
        {
            signal = obj.Signal();
            return true;
        }
        signal = null;
        return false;
    }
}

/// <summary>Resolves pins from a <see cref="DirectSimSession"/> and optional <see cref="DirectProtocolClock"/>.</summary>
public sealed class DirectPinResolver : IPinResolver
{
    readonly DirectSimSession session;
    readonly DirectProtocolClock? clock;
    readonly Dictionary<string, DirectSignalInfo> signals = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Creates a pin resolver over <paramref name="session"/>.</summary>
    public DirectPinResolver(DirectSimSession session, DirectProtocolClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        this.session = session;
        this.clock = clock;
        foreach (var sig in session.Model.Signals)
            signals.TryAdd(sig.Name, sig);
    }

    /// <inheritdoc />
    public bool TryResolveBit(string name, out IBitPin? pin)
    {
        if (signals.TryGetValue(name, out var info) && info.Width == 1)
        {
            pin = new DirectBitPin(session, session.Port<W1>(info.Name), clock);
            return true;
        }
        pin = null;
        return false;
    }

    /// <inheritdoc />
    public bool TryResolveWide(string name, out IWideVectorPin? pin)
    {
        if (signals.TryGetValue(name, out var info))
        {
            pin = new DirectWidePin(session, info, clock);
            return true;
        }
        pin = null;
        return false;
    }
}

/// <summary>In-memory dictionary-backed <see cref="IPinResolver"/> for testing <c>FromPrefix</c> bus wiring.</summary>
public sealed class VirtualPinResolver : IPinResolver
{
    readonly Dictionary<string, IBitPin> bits = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, IWideVectorPin> wides = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Registers a 1-bit pin under <paramref name="name"/>.</summary>
    public VirtualPinResolver AddBit(string name, IBitPin pin) { bits[name] = pin; return this; }

    /// <summary>Registers a wide vector pin under <paramref name="name"/>.</summary>
    public VirtualPinResolver AddWide(string name, IWideVectorPin pin) { wides[name] = pin; return this; }

    /// <summary>Registers a typed <see cref="IVectorPin{W}"/> under <paramref name="name"/>.</summary>
    public VirtualPinResolver AddVector<W>(string name, IVectorPin<W> pin) where W : struct, IWidth
        => AddWide(name, new TypedVectorAsWidePin<W>(pin));

    /// <inheritdoc />
    public bool TryResolveBit(string name, out IBitPin? pin) => bits.TryGetValue(name, out pin);

    /// <inheritdoc />
    public bool TryResolveWide(string name, out IWideVectorPin? pin) => wides.TryGetValue(name, out pin);
}

/// <summary>Helper routines for prefix-based signal discovery (<c>FromPrefix</c>).</summary>
public static class PinResolutionHelpers
{
    /// <summary>Combines <paramref name="prefix"/> and <paramref name="signalName"/> with <paramref name="separator"/> when prefix is non-empty.</summary>
    public static string BuildName(string prefix, string signalName, string separator = "_")
    {
        if (string.IsNullOrEmpty(prefix)) return signalName;
        if (prefix.EndsWith(separator, StringComparison.Ordinal)) return prefix + signalName;
        return prefix + separator + signalName;
    }

    /// <summary>Resolves a required 1-bit pin matching any candidate suffix under <paramref name="prefix"/>.</summary>
    public static IBitPin RequireBit(this IPinResolver resolver, string prefix, params string[] suffixes)
    {
        if (TryBit(resolver, prefix, out var pin, suffixes)) return pin!;
        string tried = string.Join(", ", suffixes.Select(s => BuildName(prefix, s)));
        throw new KeyNotFoundException($"Missing required 1-bit signal (tried: {tried}).");
    }

    /// <summary>Resolves an optional 1-bit pin matching any candidate suffix under <paramref name="prefix"/>.</summary>
    public static IBitPin? OptionalBit(this IPinResolver resolver, string prefix, params string[] suffixes)
        => TryBit(resolver, prefix, out var pin, suffixes) ? pin : null;

    /// <summary>Resolves a required wide vector pin matching any candidate suffix under <paramref name="prefix"/>.</summary>
    public static IWideVectorPin RequireWide(this IPinResolver resolver, string prefix, params string[] suffixes)
    {
        if (TryWide(resolver, prefix, out var pin, suffixes)) return pin!;
        string tried = string.Join(", ", suffixes.Select(s => BuildName(prefix, s)));
        throw new KeyNotFoundException($"Missing required vector signal (tried: {tried}).");
    }

    /// <summary>Resolves an optional wide vector pin matching any candidate suffix under <paramref name="prefix"/>.</summary>
    public static IWideVectorPin? OptionalWide(this IPinResolver resolver, string prefix, params string[] suffixes)
        => TryWide(resolver, prefix, out var pin, suffixes) ? pin : null;

    static bool TryBit(IPinResolver resolver, string prefix, out IBitPin? pin, params string[] suffixes)
    {
        for (int i = 0; i < suffixes.Length; i++)
            if (resolver.TryResolveBit(BuildName(prefix, suffixes[i]), out pin)) return true;
        pin = null;
        return false;
    }

    static bool TryWide(IPinResolver resolver, string prefix, out IWideVectorPin? pin, params string[] suffixes)
    {
        for (int i = 0; i < suffixes.Length; i++)
            if (resolver.TryResolveWide(BuildName(prefix, suffixes[i]), out pin)) return true;
        pin = null;
        return false;
    }
}
