namespace SharpTestBench.Protocols;

/// <summary>One AXI-Stream beat carrying fixed-width data and optional packet boundary marker.</summary>
/// <typeparam name="WData">Compile-time data bus width.</typeparam>
/// <param name="Data">Unsigned beat data.</param>
/// <param name="Last">True when <c>tlast</c> is asserted.</param>
public readonly record struct AxiStreamBeat<WData>(UInt<WData> Data, bool Last = false) where WData : struct, IWidth;

/// <summary>Backpressure policy controlling <c>tready</c> assertion on an <see cref="AxiStreamSlave{WData}"/>.</summary>
public abstract class BackpressurePolicy
{
    /// <summary>Decide whether <c>tready</c> is high on the upcoming cycle.</summary>
    public abstract bool NextReady(ulong cycle);

    /// <summary>Policy keeping <c>tready</c> permanently asserted.</summary>
    public static BackpressurePolicy AlwaysReady { get; } = new AlwaysReadyPolicy();

    /// <summary>Policy asserting <c>tready</c> for <paramref name="readyCycles"/> then stalling for <paramref name="stallCycles"/>.</summary>
    public static BackpressurePolicy Periodic(int readyCycles, int stallCycles) => new PeriodicPolicy(readyCycles, stallCycles);

    /// <summary>Deterministic random backpressure asserting <c>tready</c> with probability <paramref name="readyPercent"/>%.</summary>
    public static BackpressurePolicy Random(SimRandom random, int readyPercent) => new RandomPolicy(random, readyPercent);

    sealed class AlwaysReadyPolicy : BackpressurePolicy
    {
        public override bool NextReady(ulong cycle) => true;
    }

    sealed class PeriodicPolicy : BackpressurePolicy
    {
        readonly int ready;
        readonly int period;
        public PeriodicPolicy(int readyCycles, int stallCycles)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(readyCycles, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(stallCycles, 0);
            ready = readyCycles;
            period = readyCycles + stallCycles;
        }
        public override bool NextReady(ulong cycle) => (int)(cycle % (ulong)period) < ready;
    }

    sealed class RandomPolicy : BackpressurePolicy
    {
        readonly SimRandom rng;
        readonly int pct;
        public RandomPolicy(SimRandom random, int readyPercent)
        {
            ArgumentNullException.ThrowIfNull(random);
            if (readyPercent is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(readyPercent));
            rng = random;
            pct = readyPercent;
        }
        public override bool NextReady(ulong cycle) => rng.Next(100) < pct;
    }
}

/// <summary>Typed AMBA AXI-Stream master BFM supporting full <c>tvalid</c>/<c>tready</c> handshaking and <c>tlast</c> framing.</summary>
/// <typeparam name="WData">Compile-time <c>tdata</c> bit width.</typeparam>
public sealed class AxiStreamMaster<WData> where WData : struct, IWidth
{
    readonly IProtocolClock clock;
    readonly IBitPin tvalid;
    readonly IBitPin? tready;
    readonly IVectorPin<WData> tdata;
    readonly IBitPin? tlast;

    /// <summary>Create an AXI-Stream master BFM over protocol pins.</summary>
    public AxiStreamMaster(IProtocolClock clock, IBitPin tvalid, IBitPin? tready, IVectorPin<WData> tdata, IBitPin? tlast = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(tvalid);
        ArgumentNullException.ThrowIfNull(tdata);
        this.clock = clock;
        this.tvalid = tvalid;
        this.tready = tready;
        this.tdata = tdata;
        this.tlast = tlast;
    }

    /// <summary>Drive a single beat and wait for the handshake (<c>tvalid &amp;&amp; tready</c>) on a rising clock edge.</summary>
    public async Task SendBeatAsync(AxiStreamBeat<WData> beat, CancellationToken cancellation = default)
    {
        tdata.Write(beat.Data);
        tlast?.Write(beat.Last);
        tvalid.Write(true);
        while (true)
        {
            await clock.RisingEdgeAsync(cancellation);
            if (tready is null || tready.Read()) break;
        }
        tvalid.Write(false);
        tlast?.Write(false);
    }

    /// <summary>Transmit a multi-beat packet, automatically asserting <c>tlast</c> on the final beat.</summary>
    public async Task SendPacketAsync(IReadOnlyList<UInt<WData>> payload, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        for (int i = 0; i < payload.Count; i++)
            await SendBeatAsync(new(payload[i], Last: i == payload.Count - 1), cancellation);
    }
}

/// <summary>Typed AMBA AXI-Stream slave/sink BFM with configurable <see cref="BackpressurePolicy"/>.</summary>
/// <typeparam name="WData">Compile-time <c>tdata</c> bit width.</typeparam>
public sealed class AxiStreamSlave<WData> where WData : struct, IWidth
{
    readonly IProtocolClock clock;
    readonly IBitPin tvalid;
    readonly IBitPin tready;
    readonly IVectorPin<WData> tdata;
    readonly IBitPin? tlast;
    readonly BackpressurePolicy backpressure;
    ulong cycle;

    /// <summary>Create an AXI-Stream slave sink with the supplied backpressure policy.</summary>
    public AxiStreamSlave(IProtocolClock clock, IBitPin tvalid, IBitPin tready, IVectorPin<WData> tdata,
        IBitPin? tlast = null, BackpressurePolicy? backpressure = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(tvalid);
        ArgumentNullException.ThrowIfNull(tready);
        ArgumentNullException.ThrowIfNull(tdata);
        this.clock = clock;
        this.tvalid = tvalid;
        this.tready = tready;
        this.tdata = tdata;
        this.tlast = tlast;
        this.backpressure = backpressure ?? BackpressurePolicy.AlwaysReady;
    }

    /// <summary>Receive <paramref name="count"/> handshaked beats while applying the configured backpressure schedule.</summary>
    public async Task<AxiStreamBeat<WData>[]> ReceiveBeatsAsync(int count, CancellationToken cancellation = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 0);
        var received = new List<AxiStreamBeat<WData>>(count);
        while (received.Count < count)
        {
            bool ready = backpressure.NextReady(cycle++);
            tready.Write(ready);
            await clock.RisingEdgeAsync(cancellation);
            if (ready && tvalid.Read())
                received.Add(new(tdata.Read(), tlast?.Read() ?? false));
        }
        tready.Write(false);
        return [.. received];
    }
}
