using System.Globalization;
using System.Text;

namespace SharpTestBench;

/// <summary>Snapshot of all monitored channel values at a single simulation cycle.</summary>
/// <param name="Cycle">Monotonically increasing cycle index.</param>
/// <param name="Values">Sampled channel values in registration order.</param>
/// <param name="ActiveJob">Name of the active <see cref="SimJob"/> when sampled, if any.</param>
public sealed record CycleSample(ulong Cycle, uint[] Values, string? ActiveJob);

/// <summary>Exception thrown when a temporal assertion fails, carrying the rolling pre-failure trace and failure metadata.</summary>
public sealed class TemporalAssertionException : Exception
{
    /// <summary>Name of the failed temporal property.</summary>
    public string PropertyName { get; }
    /// <summary>Cycle index at which the violation was detected.</summary>
    public ulong ViolationCycle { get; }
    /// <summary>Cycle index at which the failing temporal obligation started.</summary>
    public ulong ObligationStartCycle { get; }
    /// <summary>Registered channel names in sample order.</summary>
    public IReadOnlyList<string> Channels { get; }
    /// <summary>Rolling ring-buffer history leading up to and including the violation cycle.</summary>
    public IReadOnlyList<CycleSample> History { get; }

    /// <summary>Create a temporal assertion failure carrying pre-failure diagnostic trace.</summary>
    public TemporalAssertionException(
        string propertyName,
        ulong violationCycle,
        ulong obligationStartCycle,
        string detail,
        IReadOnlyList<string> channels,
        IReadOnlyList<CycleSample> history)
        : base(FormatMessage(propertyName, violationCycle, obligationStartCycle, detail, channels, history))
    {
        PropertyName = propertyName;
        ViolationCycle = violationCycle;
        ObligationStartCycle = obligationStartCycle;
        Channels = channels;
        History = history;
    }

    /// <summary>Export a GTKWave savefile (<c>.gtkw</c>) zoomed to the failure window with named markers.</summary>
    /// <param name="vcdPath">Path to the VCD waveform file.</param>
    /// <param name="scopePrefix">HDL scope prefix for signal paths (for example <c>top</c>).</param>
    /// <param name="timeStepPerCycle">VCD time units per cycle.</param>
    /// <returns>Complete <c>.gtkw</c> file text.</returns>
    public string ExportGtkWaveSaveFile(string vcdPath, string scopePrefix = "top", ulong timeStepPerCycle = 10)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vcdPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(scopePrefix);
        ulong startTime = ObligationStartCycle * timeStepPerCycle;
        ulong failTime = ViolationCycle * timeStepPerCycle;
        var sb = new StringBuilder();
        sb.AppendLine("[*]");
        sb.AppendLine($"[*] SharpTestBench Temporal Assertion Failure: {PropertyName}");
        sb.AppendLine("[*]");
        sb.AppendLine($"[dumpfile] \"{vcdPath}\"");
        sb.AppendLine($"[timestart] {(startTime > 2 * timeStepPerCycle ? startTime - 2 * timeStepPerCycle : 0).ToString(CultureInfo.InvariantCulture)}");
        sb.AppendLine($"*{failTime.ToString(CultureInfo.InvariantCulture)} -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1");
        sb.AppendLine($"[markername] A {PropertyName}_start@{ObligationStartCycle.ToString(CultureInfo.InvariantCulture)}");
        sb.AppendLine($"[markername] B {PropertyName}_fail@{ViolationCycle.ToString(CultureInfo.InvariantCulture)}");
        foreach (var channel in Channels)
            sb.AppendLine($"{scopePrefix}.{channel}");
        return sb.ToString();
    }

    static string FormatMessage(string property, ulong failCycle, ulong startCycle, string detail,
        IReadOnlyList<string> channels, IReadOnlyList<CycleSample> history)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Temporal assertion '{property}' failed at cycle {failCycle.ToString(CultureInfo.InvariantCulture)} (obligation started at cycle {startCycle.ToString(CultureInfo.InvariantCulture)}): {detail}");
        if (history.Count > 0)
        {
            sb.Append("  cycle | ").Append(string.Join(" | ", channels)).AppendLine(" | job");
            foreach (var row in history)
            {
                sb.Append("  ").Append(row.Cycle.ToString(CultureInfo.InvariantCulture).PadLeft(5)).Append(" | ");
                for (int i = 0; i < row.Values.Length; i++)
                {
                    if (i > 0) sb.Append(" | ");
                    sb.Append("0x").Append(row.Values[i].ToString("X", CultureInfo.InvariantCulture).PadLeft(Math.Max(1, channels[i].Length - 2)));
                }
                sb.Append(" | ").AppendLine(row.ActiveJob ?? "-");
            }
        }
        return sb.ToString();
    }
}

/// <summary>Zero-allocation-per-cycle read-only view over the current and previous cycle's monitored channel values.</summary>
public readonly ref struct CycleFrame
{
    readonly ReadOnlySpan<uint> current;
    readonly ReadOnlySpan<uint> previous;
    readonly bool hasPrevious;

    internal CycleFrame(ulong cycle, ReadOnlySpan<uint> current, ReadOnlySpan<uint> previous, bool hasPrevious)
    {
        Cycle = cycle;
        this.current = current;
        this.previous = previous;
        this.hasPrevious = hasPrevious;
    }

    /// <summary>Current cycle index.</summary>
    public ulong Cycle { get; }
    /// <summary>True when a previous cycle sample is available for edge/stability predicates.</summary>
    public bool HasPrevious => hasPrevious;
    /// <summary>Current unsigned value of channel <paramref name="index"/>.</summary>
    public uint this[int index] => current[index];
    /// <summary>True when channel <paramref name="index"/> is nonzero on the current cycle.</summary>
    public bool High(int index) => current[index] != 0;
    /// <summary>True when channel <paramref name="index"/> transitioned from 0 to nonzero on this cycle.</summary>
    public bool Rose(int index) => hasPrevious && previous[index] == 0 && current[index] != 0;
    /// <summary>True when channel <paramref name="index"/> transitioned from nonzero to 0 on this cycle.</summary>
    public bool Fell(int index) => hasPrevious && previous[index] != 0 && current[index] == 0;
    /// <summary>True when channel <paramref name="index"/> changed value from the previous cycle.</summary>
    public bool Changed(int index) => hasPrevious && previous[index] != current[index];
    /// <summary>True when channel <paramref name="index"/> remained equal to the previous cycle.</summary>
    public bool Stable(int index) => !hasPrevious || previous[index] == current[index];
    /// <summary>Previous cycle value of channel <paramref name="index"/> (or 0 on cycle 0).</summary>
    public uint Previous(int index) => hasPrevious ? previous[index] : 0;
}

/// <summary>Predicate evaluated over a single <see cref="CycleFrame"/> without heap allocations.</summary>
/// <param name="frame">Current and previous sampled cycle values.</param>
/// <returns>True when the condition holds.</returns>
public delegate bool CyclePredicate(CycleFrame frame);

/// <summary>Cycle-accurate SVA-in-C# temporal assertion and protocol monitor engine.
/// Evaluates overlapping temporal obligations in one <see cref="SignalReadBatch"/> crossing per clock edge
/// and maintains a rolling pre-failure ring buffer for immediate diagnostics and GTKWave export.</summary>
public sealed class TemporalMonitor
{
    interface IPropertyChecker
    {
        string Name { get; }
        void Step(CycleFrame frame, TemporalMonitor owner);
        void CheckPendingAtEnd(ulong lastCycle, TemporalMonitor owner);
    }

    sealed class AlwaysChecker(string name, CyclePredicate predicate, bool invert) : IPropertyChecker
    {
        public string Name => name;
        public void Step(CycleFrame frame, TemporalMonitor owner)
        {
            bool ok = invert ? !predicate(frame) : predicate(frame);
            if (!ok)
                owner.Fail(name, frame.Cycle, frame.Cycle, invert ? "Forbidden condition occurred." : "Invariant violated.");
        }
        public void CheckPendingAtEnd(ulong lastCycle, TemporalMonitor owner) { }
    }

    sealed class ImpliesWithinChecker(string name, CyclePredicate antecedent, CyclePredicate consequent, uint minCycles, uint maxCycles) : IPropertyChecker
    {
        readonly Queue<ulong> pendingStarts = new();
        public string Name => name;

        public void Step(CycleFrame frame, TemporalMonitor owner)
        {
            if (antecedent(frame))
                pendingStarts.Enqueue(frame.Cycle);

            int remaining = pendingStarts.Count;
            for (int i = 0; i < remaining; i++)
            {
                ulong start = pendingStarts.Dequeue();
                ulong elapsed = frame.Cycle - start;
                if (elapsed >= minCycles && consequent(frame))
                    continue;
                if (elapsed >= maxCycles)
                    owner.Fail(name, frame.Cycle, start, $"Consequent was not satisfied within [{minCycles}..{maxCycles}] cycles.");
                pendingStarts.Enqueue(start);
            }
        }

        public void CheckPendingAtEnd(ulong lastCycle, TemporalMonitor owner)
        {
            if (pendingStarts.Count > 0)
            {
                ulong oldest = pendingStarts.Peek();
                owner.Fail(name, lastCycle, oldest, $"Simulation ended with {pendingStarts.Count} unresolved temporal obligation(s).");
            }
        }
    }

    sealed class StableWhileChecker(string name, int channelIndex, CyclePredicate holdPredicate) : IPropertyChecker
    {
        bool armed;
        uint expected;
        ulong armedCycle;
        public string Name => name;

        public void Step(CycleFrame frame, TemporalMonitor owner)
        {
            if (armed && frame[channelIndex] != expected)
                owner.Fail(name, frame.Cycle, armedCycle,
                    $"Channel '{owner.channels[channelIndex]}' changed from 0x{expected:X} to 0x{frame[channelIndex]:X} while hold condition was active.");

            if (holdPredicate(frame))
            {
                if (!armed)
                {
                    armed = true;
                    expected = frame[channelIndex];
                    armedCycle = frame.Cycle;
                }
            }
            else
            {
                armed = false;
            }
        }

        public void CheckPendingAtEnd(ulong lastCycle, TemporalMonitor owner) { }
    }

    sealed class UntilChecker(string name, CyclePredicate trigger, CyclePredicate hold, CyclePredicate release, uint maxCycles) : IPropertyChecker
    {
        bool active;
        ulong startCycle;
        public string Name => name;

        public void Step(CycleFrame frame, TemporalMonitor owner)
        {
            if (!active && trigger(frame))
            {
                active = true;
                startCycle = frame.Cycle;
            }
            if (!active) return;

            if (release(frame))
            {
                active = false;
                return;
            }
            if (!hold(frame))
                owner.Fail(name, frame.Cycle, startCycle, "Hold predicate dropped before release condition was met.");
            if (maxCycles > 0 && frame.Cycle - startCycle >= maxCycles)
                owner.Fail(name, frame.Cycle, startCycle, $"Release condition did not occur within {maxCycles} cycles.");
        }

        public void CheckPendingAtEnd(ulong lastCycle, TemporalMonitor owner)
        {
            if (active)
                owner.Fail(name, lastCycle, startCycle, "Until obligation remained active at end of run.");
        }
    }

    readonly string[] channels;
    readonly List<IPropertyChecker> checkers = [];
    readonly CycleSample?[] ring;
    readonly uint[] previous;
    int ringCursor;
    int ringCount;
    bool hasPrevious;
    ulong lastCycle;
    bool stepped;

    /// <summary>Create a temporal monitor over a fixed list of named channels.</summary>
    /// <param name="channels">Ordered channel names corresponding to indices passed into predicates.</param>
    /// <param name="historyDepth">Rolling pre-failure ring-buffer depth.</param>
    public TemporalMonitor(IReadOnlyList<string> channels, int historyDepth = 32)
    {
        ArgumentNullException.ThrowIfNull(channels);
        if (channels.Count == 0) throw new ArgumentException("At least one channel is required.", nameof(channels));
        ArgumentOutOfRangeException.ThrowIfLessThan(historyDepth, 1);
        this.channels = [.. channels];
        ring = new CycleSample?[historyDepth];
        previous = new uint[channels.Count];
    }

    /// <summary>Channel names registered on this monitor.</summary>
    public IReadOnlyList<string> Channels => channels;

    /// <summary>Assert an invariant holds on every sampled cycle.</summary>
    public TemporalMonitor Always(string name, CyclePredicate predicate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(predicate);
        checkers.Add(new AlwaysChecker(name, predicate, invert: false));
        return this;
    }

    /// <summary>Assert a forbidden condition never occurs on any sampled cycle.</summary>
    public TemporalMonitor Never(string name, CyclePredicate predicate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(predicate);
        checkers.Add(new AlwaysChecker(name, predicate, invert: true));
        return this;
    }

    /// <summary>Assert SVA-style bounded implication: <c>antecedent |-&gt; ##[minCycles:maxCycles] consequent</c>.</summary>
    public TemporalMonitor ImpliesWithin(string name, CyclePredicate antecedent, CyclePredicate consequent, uint minCycles, uint maxCycles)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(antecedent);
        ArgumentNullException.ThrowIfNull(consequent);
        if (minCycles > maxCycles) throw new ArgumentException("minCycles must not exceed maxCycles.");
        checkers.Add(new ImpliesWithinChecker(name, antecedent, consequent, minCycles, maxCycles));
        return this;
    }

    /// <summary>Assert that channel <paramref name="channelIndex"/> stays constant across cycles while <paramref name="holdPredicate"/> holds (e.g., AXI <c>valid &amp;&amp; !ready</c>).</summary>
    public TemporalMonitor StableWhile(string name, int channelIndex, CyclePredicate holdPredicate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(holdPredicate);
        if (channelIndex < 0 || channelIndex >= channels.Length)
            throw new ArgumentOutOfRangeException(nameof(channelIndex));
        checkers.Add(new StableWhileChecker(name, channelIndex, holdPredicate));
        return this;
    }

    /// <summary>Assert that once <paramref name="trigger"/> fires, <paramref name="hold"/> remains true until <paramref name="release"/> occurs (within <paramref name="maxCycles"/> if nonzero).</summary>
    public TemporalMonitor Until(string name, CyclePredicate trigger, CyclePredicate hold, CyclePredicate release, uint maxCycles = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(trigger);
        ArgumentNullException.ThrowIfNull(hold);
        ArgumentNullException.ThrowIfNull(release);
        checkers.Add(new UntilChecker(name, trigger, hold, release, maxCycles));
        return this;
    }

    /// <summary>Evaluate all registered properties against one cycle sample.</summary>
    /// <param name="cycle">Cycle number.</param>
    /// <param name="sample">Channel values in registration order.</param>
    public void Step(ulong cycle, ReadOnlySpan<uint> sample)
    {
        if (sample.Length != channels.Length)
            throw new ArgumentException($"Expected {channels.Length} channel values, got {sample.Length}.", nameof(sample));

        var copy = sample.ToArray();
        ring[ringCursor] = new CycleSample(cycle, copy, SimJob.Current?.Name);
        ringCursor = (ringCursor + 1) % ring.Length;
        if (ringCount < ring.Length) ringCount++;

        var frame = new CycleFrame(cycle, sample, previous, hasPrevious);
        foreach (var checker in checkers)
            checker.Step(frame, this);

        sample.CopyTo(previous);
        hasPrevious = true;
        lastCycle = cycle;
        stepped = true;
    }

    /// <summary>Verify no bounded temporal obligations remain unresolved at end of simulation.</summary>
    public void AssertNoPendingObligations()
    {
        if (!stepped) return;
        foreach (var checker in checkers)
            checker.CheckPendingAtEnd(lastCycle, this);
    }

    /// <summary>Run this monitor continuously on every rising edge of <paramref name="clock"/> using one <see cref="SignalReadBatch"/> crossing per cycle.</summary>
    /// <param name="clock">1-bit clock signal.</param>
    /// <param name="signals">Signals matching <see cref="Channels"/> in registration order.</param>
    /// <param name="cancellation">Cancellation token ending monitoring cleanly.</param>
    public async Task RunAsync(Signal<W1> clock, IReadOnlyList<Signal> signals, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(signals);
        if (signals.Count != channels.Length)
            throw new ArgumentException("Signal list length must match registered channel count.", nameof(signals));
        var batch = new SignalReadBatch([.. signals]);
        var buffer = new uint[channels.Length];
        ulong cycle = 0;
        while (!cancellation.IsCancellationRequested)
        {
            await Triggers.RisingEdge(clock).AsTask(cancellation);
            await Triggers.ReadOnly().AsTask(cancellation);
            batch.Read(buffer);
            Step(cycle++, buffer);
        }
    }

    void Fail(string property, ulong violationCycle, ulong startCycle, string detail)
    {
        var history = new List<CycleSample>(ringCount);
        int oldest = (ringCursor - ringCount + ring.Length) % ring.Length;
        for (int i = 0; i < ringCount; i++)
        {
            var entry = ring[(oldest + i) % ring.Length];
            if (entry is not null) history.Add(entry);
        }
        throw new TemporalAssertionException(property, violationCycle, startCycle, detail, channels, history);
    }
}
