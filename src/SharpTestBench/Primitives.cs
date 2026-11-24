namespace SharpTestBench;
/// <summary>Manual-reset simulation event. Set wakes existing and future waiters until Clear.</summary>
public sealed class SimEvent
{
    readonly Dictionary<long, Action<Exception?>> waiters = new();
    long next;
    bool set;
    /// <summary>Whether the event is currently set.</summary>
    public bool IsSet => set;
    static SimRuntime Runtime => SimRuntime.Active ?? throw new InvalidOperationException("No runtime");

    /// <summary>Set the event and wake all currently waiting tasks.</summary>
    public void Set()
    {
        Runtime.CheckThread();
        set = true;
        var pending = waiters.Values.ToArray();
        waiters.Clear();
        foreach (var w in pending)
            w(null);
    }

    /// <summary>Reset the event to the unset state.</summary>
    public void Clear()
    {
        Runtime.CheckThread();
        set = false;
    }

    /// <summary>Create a trigger that completes immediately if set, or when the event is next set.</summary>
    public Trigger Wait() => new EventTrigger(this);
    sealed class EventTrigger(SimEvent ev) : Trigger
    {
        protected internal override IDisposable Subscribe(SimRuntime runtime, Action<Exception?> complete)
        {
            runtime.CheckThread();
            if (ev.set)
            {
                complete(null);
                return new ActionDisposable(() =>
                {
                });
            }

            long id = ++ev.next;
            ev.waiters.Add(id, complete);
            return new ActionDisposable(() => ev.waiters.Remove(id));
        }
    }
}

/// <summary>FIFO semaphore. Cancellation returns granted-but-unconsumed permits.</summary>
public sealed class SimSemaphore
{
    int count;
    readonly int maximum;
    readonly Queue<Waiter> waiting = new();
    sealed class Waiter
    {
        internal readonly SimEvent Ready = new();
        internal bool Granted, Cancelled;
    }

    /// <summary>Create a simulation semaphore with an initial permit count and maximum capacity.</summary>
    public SimSemaphore(int initial, int maximum = int.MaxValue)
    {
        if (initial < 0 || maximum < 1 || initial > maximum)
            throw new ArgumentOutOfRangeException();
        count = initial;
        this.maximum = maximum;
    }

    /// <summary>Number of currently unreserved permits available.</summary>
    public int CurrentCount => count;

    // Reserved permits belong to queued acquirers; immediate callers cannot steal them.
    internal bool TryAcquire()
    {
        (SimRuntime.Active ?? throw new InvalidOperationException("No runtime")).CheckThread();
        if (count == 0) return false;
        count--;
        return true;
    }

    /// <summary>Acquire a permit, waiting in FIFO order if none are immediately available.</summary>
    public async Task Acquire(CancellationToken? token = null)
    {
        var r = SimRuntime.Active ?? throw new InvalidOperationException("No runtime");
        r.CheckThread();
        var effectiveToken = token ?? r.DefaultCancellation;
        effectiveToken.ThrowIfCancellationRequested();
        if (count > 0)
        {
            count--;
            return;
        }

        var w = new Waiter();
        waiting.Enqueue(w);
        try
        {
            await w.Ready.Wait().WithCancellation(effectiveToken);
            // Grant delivery may have queued this continuation before cancellation.
            // Do not transfer ownership of a cancelled, unconsumed reservation.
            effectiveToken.ThrowIfCancellationRequested();
        }
        catch
        {
            w.Cancelled = true;
            if (w.Granted)
                Release();
            throw;
        }
    }

    /// <summary>Release a permit to the next queued waiter, or return it to the available count.</summary>
    public void Release()
    {
        (SimRuntime.Active ?? throw new InvalidOperationException("No runtime")).CheckThread();
        while (waiting.TryDequeue(out var w))
        {
            if (w.Cancelled)
                continue;
            w.Granted = true;
            w.Ready.Set();
            return;
        }

        if (count == maximum)
            throw new InvalidOperationException("Semaphore over-release");
        count++;
    }
}

/// <summary>FIFO mutual-exclusion lock for simulation tasks.</summary>
public sealed class SimLock
{
    readonly SimSemaphore semaphore = new(1, 1);
    /// <summary>True while held or reserved for the next queued acquirer.</summary>
    public bool IsLocked => semaphore.CurrentCount == 0;
    /// <summary>Acquire the lock and return a handle that releases it when disposed.</summary>
    public async Task<IDisposable> Acquire(CancellationToken? token = null)
    {
        await semaphore.Acquire(token);
        return new ActionDisposable(semaphore.Release);
    }
}

/// <summary>Shared simulation queue coordination; custom storage subclasses are not supported.</summary>
/// <typeparam name="T">Type of item transferred between simulation tasks.</typeparam>
public abstract class SimQueueBase<T>
{
    bool inserting;
    private protected abstract void Insert(T value);
    private protected abstract T Remove();
    void CheckOperation()
    {
        (SimRuntime.Active ?? throw new InvalidOperationException("No active simulation")).CheckThread();
        if (inserting) throw new InvalidOperationException("Queue operations cannot reenter a priority comparer");
    }
    void InsertReserved(T value)
    {
        inserting = true;
        try { Insert(value); }
        catch { slots.Release(); throw; }
        finally { inserting = false; }
        items.Release();
    }
    readonly SimSemaphore items = new(0);
    readonly SimSemaphore slots;
    /// <summary>Create a queue with a strictly positive capacity; the default is int.MaxValue.</summary>
    /// <param name="capacity">Maximum number of stored items.</param>
    private protected SimQueueBase(int capacity)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        slots = new(capacity, capacity);
        Capacity = capacity;
    }

    /// <summary>Maximum number of stored items.</summary>
    public int Capacity { get; }
    /// <summary>Stored item count, including items reserved for pending consumers.</summary>
    public abstract int Count { get; }
    /// <summary>True when no items are physically stored; does not describe reserved permits.</summary>
    public bool IsEmpty => Count == 0;
    /// <summary>True when stored item count reaches Capacity; pending producers may reserve free slots.</summary>
    public bool IsFull => Count == Capacity;

    /// <summary>Wait for an available slot, then insert an item in queue order.</summary>
    /// <param name="value">Item to append.</param>
    /// <param name="token">Cancellation token, or null to inherit the simulation task's token.</param>
    public async Task Put(T value, CancellationToken? token = null)
    {
        CheckOperation();
        await slots.Acquire(token);
        InsertReserved(value);
    }

    /// <summary>Wait for an available item, then remove the next stored item.</summary>
    /// <param name="token">Cancellation token, or null to inherit the simulation task's token.</param>
    /// <returns>The next available item.</returns>
    public async Task<T> Get(CancellationToken? token = null)
    {
        CheckOperation();
        await items.Acquire(token);
        var result = Remove();
        slots.Release();
        return result;
    }

    /// <summary>Append immediately if an unreserved slot exists; never waits or advances simulation time.</summary>
    /// <param name="value">Item to append.</param>
    /// <returns>False when all slots are occupied or reserved by pending producers.</returns>
    public bool TryPut(T value)
    {
        CheckOperation();
        if (!slots.TryAcquire()) return false;
        InsertReserved(value);
        return true;
    }

    /// <summary>Remove immediately if an unreserved item exists; never steals from a pending consumer.</summary>
    /// <param name="value">The removed item, or default when no item is available.</param>
    /// <returns>True when an item was removed. False may occur with Count greater than zero during handoff.</returns>
    public bool TryGet([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T value)
    {
        CheckOperation();
        if (!items.TryAcquire()) { value = default!; return false; }
        value = Remove();
        slots.Release();
        return true;
    }
}

/// <summary>FIFO simulation queue. Pending waiters receive permits in arrival order.</summary>
public sealed class SimQueue<T> : SimQueueBase<T>
{
    readonly Queue<T> queue = new();
    /// <summary>Create a FIFO queue with strictly positive capacity.</summary>
    public SimQueue(int capacity = int.MaxValue) : base(capacity) { }
    /// <inheritdoc/>
    public override int Count => queue.Count;
    private protected override void Insert(T value) => queue.Enqueue(value);
    private protected override T Remove() => queue.Dequeue();
}

/// <summary>Last-in-first-out simulation queue. Waiter permits remain FIFO.</summary>
public sealed class SimLifoQueue<T> : SimQueueBase<T>
{
    readonly Stack<T> stack = new();
    /// <summary>Create a LIFO queue with strictly positive capacity.</summary>
    public SimLifoQueue(int capacity = int.MaxValue) : base(capacity) { }
    /// <inheritdoc/>
    public override int Count => stack.Count;
    private protected override void Insert(T value) => stack.Push(value);
    private protected override T Remove() => stack.Pop();
}

/// <summary>Smallest-first simulation queue, with insertion order preserved for equal priorities.</summary>
/// <remarks>Comparison uses the whole payload unless a comparer is supplied. Comparers must be
/// consistent and must not mutate queued sort keys or reenter queue operations. Comparer exceptions
/// leave contents and capacity unchanged. Sorted storage uses O(log n) comparisons and O(n) movement.</remarks>
public sealed class SimPriorityQueue<T> : SimQueueBase<T>
{
    readonly List<T> values = new();
    readonly IComparer<T> comparer;
    /// <summary>Create a priority queue with strictly positive capacity and an optional payload comparer.</summary>
    public SimPriorityQueue(int capacity = int.MaxValue, IComparer<T>? comparer = null) : base(capacity)
        => this.comparer = comparer ?? Comparer<T>.Default;
    /// <inheritdoc/>
    public override int Count => values.Count;
    private protected override void Insert(T value)
    {
        // Find the upper bound before mutating storage: comparison failure is transactional.
        int low = 0, high = values.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (comparer.Compare(value, values[middle]) < 0) high = middle;
            else low = middle + 1;
        }
        values.Insert(low, value);
    }
    private protected override T Remove()
    {
        T value = values[0];
        values.RemoveAt(0);
        return value;
    }
}

/// <summary>Clock engine selection. Auto uses validated native support when available.</summary>
public enum ClockImplementation
{
    /// <summary>Use native clock support when validated and enabled; otherwise use the managed clock.</summary>
    Auto,
    /// <summary>Always drive clock edges using managed timer triggers.</summary>
    Managed,
    /// <summary>Require native clock support and fail if unavailable.</summary>
    Native
}

/// <summary>Adjustable one-bit clock with equivalent managed and native pulse timing.</summary>
/// <remarks>Run begins low, deposits edges at ReadWrite, and stops without an extra
/// edge on cancellation. Period updates affect the next complete low/high pair.</remarks>
public sealed class SimClock
{
    readonly Signal signal;
    readonly ClockImplementation implementation;
    ulong high, low;
    bool running;
    NativeClockSession? native;
    /// <summary>Create an idle clock. Native explicitly requires a validated backend and ABI support.</summary>
    public SimClock(Signal signal, ulong period, ulong? highSteps = null, ClockImplementation implementation = ClockImplementation.Auto)
    {
        ArgumentNullException.ThrowIfNull(signal);
        if (signal.Width != 1) throw new ArgumentException("Clock must be one bit");
        if (!Enum.IsDefined(implementation)) throw new ArgumentOutOfRangeException(nameof(implementation));
        this.signal = signal;
        this.implementation = implementation;
        SetPeriod(period, highSteps);
    }

    /// <summary>The signal driven by this clock; access requires its simulator thread.</summary>
    public Signal Signal { get { signal.Runtime.CheckThread(); return signal; } }
    /// <summary>Configured period for the next full cycle, in simulator steps.</summary>
    public ulong PeriodSteps { get { signal.Runtime.CheckThread(); return high + low; } }
    /// <summary>Configured high duration for the next full cycle.</summary>
    public ulong HighSteps { get { signal.Runtime.CheckThread(); return high; } }
    /// <summary>Configured low duration for the next full cycle.</summary>
    public ulong LowSteps { get { signal.Runtime.CheckThread(); return low; } }
    /// <summary>Requested implementation policy; Auto does not describe the resolved backend.</summary>
    public ClockImplementation Implementation { get { signal.Runtime.CheckThread(); return implementation; } }
    /// <summary>Whether a run owns this clock, including native cleanup until ownership is released.</summary>
    public bool IsRunning { get { signal.Runtime.CheckThread(); return running; } }

    /// <summary>Set timing for the next full cycle; the current pulse pair keeps its original timing.</summary>
    public void SetPeriod(ulong period, ulong? highSteps = null)
    {
        signal.Runtime.CheckThread();
        if (period < 2) throw new ArgumentOutOfRangeException(nameof(period));
        ulong nextHigh = highSteps ?? period / 2;
        if (nextHigh == 0 || nextHigh >= period) throw new ArgumentOutOfRangeException(nameof(highSteps));
        native?.Update(nextHigh, period - nextHigh);
        high = nextHigh; low = period - high;
    }

    /// <summary>Run until cancellation; only one run may own this clock instance at a time.</summary>
    public async Task Run(CancellationToken token)
    {
        signal.Runtime.CheckWrite();
        token.ThrowIfCancellationRequested();
        if (running) throw new InvalidOperationException("Clock is already running");
        bool supported = signal.Runtime.Capabilities[SimulatorFeature.NativeClock].IsSupported;
        if (implementation == ClockImplementation.Native && !supported)
            signal.Runtime.Capabilities.Require(SimulatorFeature.NativeClock);
        bool useNative = implementation == ClockImplementation.Native ||
            (implementation == ClockImplementation.Auto && PerformanceOptions.NativeClock && supported);
        running = true;
        try
        {
            signal.WriteBit(false);
            if (useNative)
            {
                native = new(signal, high, low);
                await native.Wait(token);
            }
            else
            {
                while (true)
                {
                    ulong cycleLow = low, cycleHigh = high;
                    await Triggers.Timer(cycleLow).WithCancellation(token);
                    signal.WriteBit(true);
                    await Triggers.Timer(cycleHigh).WithCancellation(token);
                    signal.WriteBit(false);
                }
            }
        }
        finally
        {
            native?.Dispose(); native = null; running = false;
        }
    }
}
