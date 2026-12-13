using System.Numerics;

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

/// <summary>Packet frame container with per-byte <c>tkeep</c>, <c>tid</c>, <c>tdest</c>, <c>tuser</c> sidebands and simulation timestamps (matching <c>cocotbext.axi.AxiStreamFrame</c>).</summary>
public sealed class AxiStreamFrame
{
    /// <summary>Frame payload bytes.</summary>
    public byte[] Data { get; set; }

    /// <summary>Optional per-byte <c>tkeep</c> qualifiers (null implies all bytes kept).</summary>
    public bool[]? Keep { get; set; }

    /// <summary>Optional per-byte <c>tid</c> values.</summary>
    public BigInteger[]? Id { get; set; }

    /// <summary>Optional per-byte <c>tdest</c> values.</summary>
    public BigInteger[]? Dest { get; set; }

    /// <summary>Optional per-byte <c>tuser</c> values.</summary>
    public BigInteger[]? User { get; set; }

    /// <summary>Simulation timestamp (ps) of the first transferred beat.</summary>
    public ulong SimTimeStart { get; set; }

    /// <summary>Simulation timestamp (ps) of the last transferred beat.</summary>
    public ulong SimTimeEnd { get; set; }

    /// <summary>Optional completion source resolved with this frame once transmission finishes.</summary>
    public TaskCompletionSource<AxiStreamFrame>? TxComplete { get; set; }

    /// <summary>Creates an <see cref="AxiStreamFrame"/> from <paramref name="data"/> and optional sidebands.</summary>
    public AxiStreamFrame(
        byte[] data,
        bool[]? keep = null,
        BigInteger[]? id = null,
        BigInteger[]? dest = null,
        BigInteger[]? user = null,
        TaskCompletionSource<AxiStreamFrame>? txComplete = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        Data = (byte[])data.Clone();
        Keep = keep is null ? null : (bool[])keep.Clone();
        Id = id is null ? null : (BigInteger[])id.Clone();
        Dest = dest is null ? null : (BigInteger[])dest.Clone();
        User = user is null ? null : (BigInteger[])user.Clone();
        TxComplete = txComplete;
    }

    /// <summary>Creates an <see cref="AxiStreamFrame"/> with scalar <c>tid</c>/<c>tdest</c>/<c>tuser</c> applied across all bytes.</summary>
    public AxiStreamFrame(
        ReadOnlySpan<byte> data,
        BigInteger? id = null,
        BigInteger? dest = null,
        BigInteger? user = null,
        TaskCompletionSource<AxiStreamFrame>? txComplete = null)
    {
        Data = data.ToArray();
        int n = Data.Length;
        if (id.HasValue) { Id = new BigInteger[n]; Array.Fill(Id, id.Value); }
        if (dest.HasValue) { Dest = new BigInteger[n]; Array.Fill(Dest, dest.Value); }
        if (user.HasValue) { User = new BigInteger[n]; Array.Fill(User, user.Value); }
        TxComplete = txComplete;
    }

    /// <summary>Strips disabled bytes where <see cref="Keep"/> is false and compacts corresponding sideband arrays in place.</summary>
    public void Compact()
    {
        if (Keep is null) return;
        int len = Math.Min(Data.Length, Keep.Length);
        var outData = new List<byte>(len);
        var outId = Id is not null ? new List<BigInteger>(len) : null;
        var outDest = Dest is not null ? new List<BigInteger>(len) : null;
        var outUser = User is not null ? new List<BigInteger>(len) : null;
        for (int i = 0; i < len; i++)
        {
            if (!Keep[i]) continue;
            outData.Add(Data[i]);
            if (outId is not null && i < Id!.Length) outId.Add(Id[i]);
            if (outDest is not null && i < Dest!.Length) outDest.Add(Dest[i]);
            if (outUser is not null && i < User!.Length) outUser.Add(User[i]);
        }
        Data = [.. outData];
        Keep = null;
        if (outId is not null) Id = [.. outId];
        if (outDest is not null) Dest = [.. outDest];
        if (outUser is not null) User = [.. outUser];
    }
}

/// <summary>Arbitrary-width AMBA AXI-Stream signal bundle supporting <c>tkeep</c>, <c>tstrb</c>, <c>tid</c>, <c>tdest</c>, <c>tuser</c>, reset, and <c>FromPrefix</c> discovery.</summary>
public sealed class AxiStreamBus
{
    /// <summary>Shared AXI-Stream clock.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Optional reset pin.</summary>
    public IBitPin? Reset { get; init; }
    /// <summary>True when <see cref="Reset"/> is active-high.</summary>
    public bool ResetActiveHigh { get; init; }

    /// <summary>Payload data (<c>tdata</c>).</summary>
    public required IWideVectorPin TData { get; init; }
    /// <summary>Transfer valid (<c>tvalid</c>).</summary>
    public required IBitPin TValid { get; init; }
    /// <summary>Optional receiver ready (<c>tready</c>).</summary>
    public IBitPin? TReady { get; init; }
    /// <summary>Optional packet end (<c>tlast</c>).</summary>
    public IBitPin? TLast { get; init; }
    /// <summary>Optional byte-lane qualifier (<c>tkeep</c>).</summary>
    public IWideVectorPin? TKeep { get; init; }
    /// <summary>Optional strobe (<c>tstrb</c>).</summary>
    public IWideVectorPin? TStrb { get; init; }
    /// <summary>Optional stream ID (<c>tid</c>).</summary>
    public IWideVectorPin? TId { get; init; }
    /// <summary>Optional stream destination (<c>tdest</c>).</summary>
    public IWideVectorPin? TDest { get; init; }
    /// <summary>Optional user sideband (<c>tuser</c>).</summary>
    public IWideVectorPin? TUser { get; init; }

    /// <summary>Number of byte lanes per beat.</summary>
    public int ByteLanes => TKeep?.Width ?? Math.Max(1, TData.Width / 8);

    /// <summary>True when <see cref="Reset"/> is asserted.</summary>
    public bool IsInReset => Reset is not null && (Reset.Read() == ResetActiveHigh);

    /// <summary>Auto-wires an <see cref="AxiStreamBus"/> using <paramref name="resolver"/> and <paramref name="prefix"/>.</summary>
    public static AxiStreamBus FromPrefix(IPinResolver resolver, IProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(clock);
        IBitPin? rst = reset ?? resolver.OptionalBit(prefix, "rst", "reset", "aresetn", "rst_n", "reset_n");
        if (rst is null && !string.IsNullOrEmpty(prefix))
            rst = resolver.OptionalBit("", "rst", "reset", "aresetn", "rst_n", "reset_n");
        return new AxiStreamBus
        {
            Clock = clock,
            Reset = rst,
            ResetActiveHigh = resetActiveHigh,
            TData = resolver.RequireWide(prefix, "tdata"),
            TValid = resolver.RequireBit(prefix, "tvalid"),
            TReady = resolver.OptionalBit(prefix, "tready"),
            TLast = resolver.OptionalBit(prefix, "tlast"),
            TKeep = resolver.OptionalWide(prefix, "tkeep"),
            TStrb = resolver.OptionalWide(prefix, "tstrb"),
            TId = resolver.OptionalWide(prefix, "tid"),
            TDest = resolver.OptionalWide(prefix, "tdest"),
            TUser = resolver.OptionalWide(prefix, "tuser")
        };
    }

    /// <summary>Auto-wires an <see cref="AxiStreamBus"/> from a live HDL <see cref="HdlObject"/> scope.</summary>
    public static AxiStreamBus FromPrefix(HdlObject scope, IProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
        => FromPrefix(new HdlPinResolver(scope), clock, prefix, reset, resetActiveHigh);

    /// <summary>Auto-wires an <see cref="AxiStreamBus"/> from a <see cref="DirectSimSession"/>.</summary>
    public static AxiStreamBus FromPrefix(DirectSimSession session, DirectProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
        => FromPrefix(new DirectPinResolver(session, clock), clock, prefix, reset, resetActiveHigh);
}

/// <summary>Queued, zero-bubble, arbitrary-width AXI-Stream source driving multi-lane frames with <c>tkeep</c>/<c>tid</c>/<c>tdest</c>/<c>tuser</c> and idle insertion.</summary>
public sealed class AxiStreamSource : IDisposable
{
    readonly AxiStreamBus bus;
    readonly int lanes;
    readonly Queue<BeatItem> beatQueue = new();
    readonly StreamSignal spaceWaiters = new();
    readonly StreamSignal idleWaiters = new();
    long queuedBytes;
    int queuedFrames;
    bool active;
    bool started;
    readonly CancellationTokenSource internalCts = new();
    Task? loopTask;

    sealed record BeatItem(
        BigInteger Data,
        BigInteger Keep,
        bool Last,
        BigInteger Id,
        BigInteger Dest,
        BigInteger User,
        int PayloadBytes,
        AxiStreamFrame? Frame,
        bool IsFirstOfFrame,
        bool IsLastOfFrame);

    /// <summary>Creates an AXI-Stream source driver bound to <paramref name="bus"/>.</summary>
    public AxiStreamSource(AxiStreamBus bus)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        lanes = bus.ByteLanes;
        this.bus.TValid.Write(false);
        this.bus.TLast?.Write(false);
    }

    /// <summary>Pause generator inserting idle (<c>tvalid=0</c>) cycles between beats.</summary>
    public PauseGenerator Pause { get; set; } = PauseGenerator.Never;

    /// <summary>Optional byte occupancy limit before <see cref="SendAsync(AxiStreamFrame, CancellationToken)"/> awaits queue drain.</summary>
    public long? QueueOccupancyLimitBytes { get; set; }

    /// <summary>Optional frame occupancy limit before <see cref="SendAsync(AxiStreamFrame, CancellationToken)"/> awaits queue drain.</summary>
    public int? QueueOccupancyLimitFrames { get; set; }

    /// <summary>Queued payload bytes awaiting transmission.</summary>
    public long QueueOccupancyBytes => queuedBytes;

    /// <summary>Queued complete frames awaiting transmission.</summary>
    public int QueueOccupancyFrames => queuedFrames;

    /// <summary>Remaining queued beat count.</summary>
    public int Count => beatQueue.Count;

    /// <summary>True when the transmit queue is empty.</summary>
    public bool Empty => beatQueue.Count == 0;

    /// <summary>True when configured occupancy limits are currently reached.</summary>
    public bool Full =>
        (QueueOccupancyLimitBytes.HasValue && queuedBytes >= QueueOccupancyLimitBytes.Value) ||
        (QueueOccupancyLimitFrames.HasValue && queuedFrames >= QueueOccupancyLimitFrames.Value);

    /// <summary>True when no transfer is active and the queue is empty.</summary>
    public bool Idle => !active && beatQueue.Count == 0;

    /// <summary>Enqueues a frame immediately without waiting.</summary>
    public void SendNowait(AxiStreamFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        EnsureStarted();
        EnqueueFrame(frame);
    }

    /// <summary>Enqueues raw bytes as a single frame without waiting.</summary>
    public void SendNowait(ReadOnlySpan<byte> data) => SendNowait(new AxiStreamFrame(data));

    /// <summary>Enqueues a frame, waiting first if queue occupancy limits are met.</summary>
    public async Task SendAsync(AxiStreamFrame frame, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ct.ThrowIfCancellationRequested();
        EnsureStarted();
        while (Full)
        {
            await spaceWaiters.WaitAsync(ct);
            ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
            ct.ThrowIfCancellationRequested();
        }
        EnqueueFrame(frame);
    }

    /// <summary>Enqueues raw bytes as a single frame, honoring occupancy limits.</summary>
    public Task SendAsync(ReadOnlySpan<byte> data, CancellationToken ct = default) => SendAsync(new AxiStreamFrame(data.ToArray()), ct);

    /// <summary>Alias for <see cref="SendAsync(AxiStreamFrame, CancellationToken)"/> matching <c>cocotbext-axi</c>.</summary>
    public Task WriteAsync(AxiStreamFrame frame, CancellationToken ct = default) => SendAsync(frame, ct);

    /// <summary>Alias for <see cref="SendAsync(ReadOnlySpan{byte}, CancellationToken)"/> matching <c>cocotbext-axi</c>.</summary>
    public Task WriteAsync(ReadOnlySpan<byte> data, CancellationToken ct = default) => SendAsync(data, ct);

    /// <summary>Discards unsent frames. A frame already offered remains owned through TLAST.</summary>
    public void Clear()
    {
        // Snapshot the boundary before callbacks can enqueue new work.
        bool retain = StartedFrame;
        var discarded = new List<AxiStreamFrame>();
        for (int i = beatQueue.Count; i > 0; i--)
        {
            var beat = beatQueue.Dequeue();
            if (retain)
            {
                beatQueue.Enqueue(beat);
                retain = !beat.IsLastOfFrame;
                continue;
            }
            queuedBytes -= beat.PayloadBytes;
            if (beat.IsLastOfFrame)
            {
                queuedFrames--;
                discarded.Add(beat.Frame!);
            }
        }
        foreach (var frame in discarded) frame.TxComplete?.TrySetCanceled();
        NotifySpace();
        NotifyIdle();
    }

    /// <summary>Waits until all queued frames have completed transmission.</summary>
    public Task WaitIdleAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
        return Idle ? Task.CompletedTask : idleWaiters.WaitAsync(ct);
    }

    // A pause between beats leaves TVALID low but the frame is still open.
    bool StartedFrame => active || (beatQueue.TryPeek(out var beat) && !beat.IsFirstOfFrame);

    void AbortStartedFrame()
    {
        if (!StartedFrame) return;
        active = false;
        BeatItem beat;
        do
        {
            beat = beatQueue.Dequeue();
            queuedBytes -= beat.PayloadBytes;
        } while (!beat.IsLastOfFrame);
        queuedFrames--;
        beat.Frame!.TxComplete?.TrySetCanceled();
        NotifySpace();
        NotifyIdle();
    }

    void EnqueueFrame(AxiStreamFrame frame)
    {
        byte[] data = frame.Data;
        int totalBeats = Math.Max(1, (data.Length + lanes - 1) / lanes);
        queuedBytes += data.Length;
        queuedFrames++;

        for (int b = 0; b < totalBeats; b++)
        {
            BigInteger word = BigInteger.Zero;
            BigInteger keep = BigInteger.Zero;
            BigInteger id = BigInteger.Zero;
            BigInteger dest = BigInteger.Zero;
            BigInteger user = BigInteger.Zero;
            int beatBytes = 0;

            for (int lane = 0; lane < lanes; lane++)
            {
                int idx = b * lanes + lane;
                if (idx >= data.Length) break;
                bool keepByte = frame.Keep is null || (idx < frame.Keep.Length && frame.Keep[idx]);
                word |= new BigInteger(data[idx]) << (lane * 8);
                if (keepByte) keep |= BigInteger.One << lane;
                if (frame.Id is not null && idx < frame.Id.Length) id = frame.Id[idx];
                if (frame.Dest is not null && idx < frame.Dest.Length) dest = frame.Dest[idx];
                if (frame.User is not null && idx < frame.User.Length) user = frame.User[idx];
                beatBytes++;
            }

            beatQueue.Enqueue(new BeatItem(
                word, keep, b == totalBeats - 1, id, dest, user, beatBytes,
                frame, b == 0, b == totalBeats - 1));
        }
    }

    void EnsureStarted()
    {
        ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
        if (started) return;
        started = true;
        loopTask = DriveLoopAsync(internalCts.Token);
    }

    async Task DriveLoopAsync(CancellationToken ct)
    {
        ulong cycle = 0;
        while (!ct.IsCancellationRequested)
        {
            if (bus.IsInReset)
            {
                bus.TValid.Write(false);
                bus.TLast?.Write(false);
                AbortStartedFrame();
                await bus.Clock.RisingEdgeAsync(ct);
                continue;
            }

            if (!active && beatQueue.Count > 0 && !Pause.ShouldPause(cycle))
            {
                DriveBeat(beatQueue.Peek());
                active = true;
                if (beatQueue.Peek().IsFirstOfFrame)
                    beatQueue.Peek().Frame!.SimTimeStart = bus.Clock.CurrentTimePs;
            }

            cycle++;
            await bus.Clock.RisingEdgeAsync(ct);

            if (bus.IsInReset) continue;
            if (active && (bus.TReady is null || bus.TReady.Read()))
            {
                var done = beatQueue.Dequeue();
                active = false;
                queuedBytes = Math.Max(0, queuedBytes - done.PayloadBytes);
                if (done.IsLastOfFrame)
                {
                    queuedFrames = Math.Max(0, queuedFrames - 1);
                    if (done.Frame is not null)
                    {
                        done.Frame.SimTimeEnd = bus.Clock.CurrentTimePs;
                        done.Frame.TxComplete?.TrySetResult(done.Frame);
                    }
                }
                NotifySpace();

                if (beatQueue.Count > 0 && !Pause.ShouldPause(cycle))
                {
                    var next = beatQueue.Peek();
                    DriveBeat(next);
                    active = true;
                    if (next.IsFirstOfFrame && next.Frame is not null)
                        next.Frame.SimTimeStart = bus.Clock.CurrentTimePs;
                }
                else
                {
                    bus.TValid.Write(false);
                    bus.TLast?.Write(false);
                    NotifyIdle();
                }
            }
        }
    }

    void DriveBeat(BeatItem b)
    {
        bus.TData.WriteBigInt(b.Data);
        bus.TKeep?.WriteBigInt(b.Keep);
        bus.TStrb?.WriteBigInt(b.Keep);
        bus.TId?.WriteBigInt(b.Id);
        bus.TDest?.WriteBigInt(b.Dest);
        bus.TUser?.WriteBigInt(b.User);
        bus.TLast?.Write(b.Last);
        bus.TValid.Write(true);
    }

    void NotifySpace()
    {
        if (!Full) spaceWaiters.Pulse();
    }

    void NotifyIdle()
    {
        if (Idle) idleWaiters.Pulse();
    }

    /// <summary>Stops the source driver task.</summary>
    public void Dispose()
    {
        if (internalCts.IsCancellationRequested) return;
        internalCts.Cancel();
        spaceWaiters.Cancel();
        idleWaiters.Cancel();
        AbortStartedFrame();
        Clear();
        internalCts.Dispose();
    }
}

/// <summary>Queued, arbitrary-width AXI-Stream sink receiving packet frames and byte streams with configurable backpressure.</summary>
public sealed class AxiStreamSink : IDisposable
{
    readonly AxiStreamBus bus;
    readonly int lanes;
    readonly Queue<AxiStreamFrame> rxQueue = new();
    readonly Queue<byte> byteBuffer = new();
    readonly StreamSignal rxWaiters = new();

    bool started;
    readonly CancellationTokenSource internalCts = new();
    Task? loopTask;

    /// <summary>Creates an AXI-Stream sink bound to <paramref name="bus"/>.</summary>
    public AxiStreamSink(AxiStreamBus bus, PauseGenerator? pauseGenerator = null)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        lanes = bus.ByteLanes;
        Pause = pauseGenerator ?? PauseGenerator.Never;
        this.bus.TReady?.Write(false);
    }

    /// <summary>Backpressure pause generator controlling <c>tready</c>.</summary>
    public PauseGenerator Pause { get; set; }

    /// <summary>Number of complete frames currently in the receive queue.</summary>
    public int Count => rxQueue.Count;

    /// <summary>True when no complete frames are queued.</summary>
    public bool Empty => rxQueue.Count == 0;

    /// <summary>Starts the receiver loop immediately (also called automatically by <see cref="RecvAsync"/> / <see cref="ReadAsync"/>).</summary>
    public void Start() => EnsureStarted();

    /// <summary>Attempts to dequeue the next received frame without waiting.</summary>
    public AxiStreamFrame? RecvNowait(bool compact = true)
    {
        EnsureStarted();
        if (rxQueue.Count == 0) return null;
        var f = rxQueue.Dequeue();
        if (compact) f.Compact();
        return f;
    }

    /// <summary>Awaits and returns the next complete received <see cref="AxiStreamFrame"/>.</summary>
    public async Task<AxiStreamFrame> RecvAsync(bool compact = true, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        EnsureStarted();
        while (rxQueue.Count == 0)
        {
            await rxWaiters.WaitAsync(ct);
            ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
            ct.ThrowIfCancellationRequested();
        }
        var f = rxQueue.Dequeue();
        if (compact) f.Compact();
        return f;
    }

    /// <summary>Reads up to <paramref name="count"/> bytes from coalesced received frames without blocking.</summary>
    public byte[] ReadNowait(int count = -1)
    {
        DrainFramesToBytes();
        int take = count < 0 ? byteBuffer.Count : Math.Min(count, byteBuffer.Count);
        byte[] result = new byte[take];
        for (int i = 0; i < take; i++) result[i] = byteBuffer.Dequeue();
        return result;
    }

    /// <summary>Reads <paramref name="count"/> bytes from coalesced received frames, waiting as needed.</summary>
    public async Task<byte[]> ReadAsync(int count, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ct.ThrowIfCancellationRequested();
        EnsureStarted();
        if (count == 0) return [];
        // Commit the dequeue only once the entire requested prefix is available.
        DrainFramesToBytes();
        while (byteBuffer.Count < count)
        {
            await rxWaiters.WaitAsync(ct);
            ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
            ct.ThrowIfCancellationRequested();
            DrainFramesToBytes();
        }
        return ReadNowait(count);
    }

    /// <summary>Clears all queued frames and byte buffers.</summary>
    public void Clear()
    {
        rxQueue.Clear();
        byteBuffer.Clear();
    }

    void DrainFramesToBytes()
    {
        while (rxQueue.Count > 0)
        {
            var f = rxQueue.Dequeue();
            f.Compact();
            foreach (byte b in f.Data) byteBuffer.Enqueue(b);
        }
    }

    void EnsureStarted()
    {
        ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
        if (started) return;
        started = true;
        loopTask = RecvLoopAsync(internalCts.Token);
    }

    async Task RecvLoopAsync(CancellationToken ct)
    {
        ulong cycle = 0;
        var curData = new List<byte>();
        var curKeep = new List<bool>();
        var curId = bus.TId is not null ? new List<BigInteger>() : null;
        var curDest = bus.TDest is not null ? new List<BigInteger>() : null;
        var curUser = bus.TUser is not null ? new List<BigInteger>() : null;
        ulong startPs = 0;
        byte[] scratch = new byte[lanes];

        while (!ct.IsCancellationRequested)
        {
            if (bus.IsInReset)
            {
                bus.TReady?.Write(false);
                curData.Clear(); curKeep.Clear(); curId?.Clear(); curDest?.Clear(); curUser?.Clear();
                await bus.Clock.RisingEdgeAsync(ct);
                continue;
            }
            bool ready = !Pause.ShouldPause(cycle++);
            bus.TReady?.Write(ready);
            await bus.Clock.RisingEdgeAsync(ct);
            if (!bus.IsInReset && ready && bus.TValid.Read())
            {
                if (curData.Count == 0) startPs = bus.Clock.CurrentTimePs;
                bus.TData.ReadBytes(scratch);
                BigInteger keepMask = bus.TKeep?.ReadBigInt() ?? ((BigInteger.One << lanes) - 1);
                BigInteger tid = bus.TId?.ReadBigInt() ?? BigInteger.Zero;
                BigInteger tdest = bus.TDest?.ReadBigInt() ?? BigInteger.Zero;
                BigInteger tuser = bus.TUser?.ReadBigInt() ?? BigInteger.Zero;
                bool last = bus.TLast?.Read() ?? true;

                for (int lane = 0; lane < lanes; lane++)
                {
                    curData.Add(scratch[lane]);
                    curKeep.Add(!((keepMask >> lane) & BigInteger.One).IsZero);
                    curId?.Add(tid);
                    curDest?.Add(tdest);
                    curUser?.Add(tuser);
                }

                if (last)
                {
                    var frame = new AxiStreamFrame(
                        [.. curData],
                        [.. curKeep],
                        curId is null ? null : [.. curId],
                        curDest is null ? null : [.. curDest],
                        curUser is null ? null : [.. curUser])
                    {
                        SimTimeStart = startPs,
                        SimTimeEnd = bus.Clock.CurrentTimePs
                    };
                    rxQueue.Enqueue(frame);
                    curData.Clear(); curKeep.Clear(); curId?.Clear(); curDest?.Clear(); curUser?.Clear();
                    rxWaiters.Pulse();
                }
            }
        }
    }

    /// <summary>Stops the sink receiver task.</summary>
    public void Dispose()
    {
        if (internalCts.IsCancellationRequested) return;
        internalCts.Cancel();
        rxWaiters.Cancel();
        internalCts.Dispose();
    }
}

/// <summary>Passive AXI-Stream bus monitor capturing frames without driving <c>tready</c> or <c>tvalid</c>.</summary>
public sealed class AxiStreamMonitor
{
    readonly AxiStreamBus bus;
    readonly List<AxiStreamFrame> frames = [];

    /// <summary>Creates a passive AXI-Stream monitor bound to <paramref name="bus"/>.</summary>
    public AxiStreamMonitor(AxiStreamBus bus) =>
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));

    /// <summary>All complete frames captured on the bus.</summary>
    public IReadOnlyList<AxiStreamFrame> ObservedFrames => frames;

    /// <summary>Event raised whenever a complete frame (<c>tlast</c> or single-beat) completes.</summary>
    public event Action<AxiStreamFrame>? FrameObserved;

    /// <summary>Monitors the stream passively until <paramref name="ct"/> is cancelled.</summary>
    public async Task MonitorAsync(CancellationToken ct, bool compact = true)
    {
        int lanes = bus.ByteLanes;
        var curData = new List<byte>();
        var curKeep = new List<bool>();
        var curId = bus.TId is not null ? new List<BigInteger>() : null;
        var curDest = bus.TDest is not null ? new List<BigInteger>() : null;
        var curUser = bus.TUser is not null ? new List<BigInteger>() : null;
        ulong startPs = 0;
        byte[] scratch = new byte[lanes];
        bool prevValid = false, prevReady = false;

        while (!ct.IsCancellationRequested)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (bus.IsInReset)
            {
                curData.Clear(); curKeep.Clear(); curId?.Clear(); curDest?.Clear(); curUser?.Clear();
                prevValid = prevReady = false;
                continue;
            }
            bool valid = bus.TValid.Read();
            bool ready = bus.TReady?.Read() ?? true;
            if (prevValid && !prevReady && !valid)
                throw new InvalidOperationException("AXI-Stream protocol violation: TVALID deasserted before TREADY.");
            prevValid = valid;
            prevReady = ready;

            if (valid && ready)
            {
                if (curData.Count == 0) startPs = bus.Clock.CurrentTimePs;
                bus.TData.ReadBytes(scratch);
                BigInteger keepMask = bus.TKeep?.ReadBigInt() ?? ((BigInteger.One << lanes) - 1);
                BigInteger tid = bus.TId?.ReadBigInt() ?? BigInteger.Zero;
                BigInteger tdest = bus.TDest?.ReadBigInt() ?? BigInteger.Zero;
                BigInteger tuser = bus.TUser?.ReadBigInt() ?? BigInteger.Zero;
                bool last = bus.TLast?.Read() ?? true;

                for (int lane = 0; lane < lanes; lane++)
                {
                    curData.Add(scratch[lane]);
                    curKeep.Add(!((keepMask >> lane) & BigInteger.One).IsZero);
                    curId?.Add(tid);
                    curDest?.Add(tdest);
                    curUser?.Add(tuser);
                }

                if (last)
                {
                    var frame = new AxiStreamFrame(
                        [.. curData],
                        [.. curKeep],
                        curId is null ? null : [.. curId],
                        curDest is null ? null : [.. curDest],
                        curUser is null ? null : [.. curUser])
                    {
                        SimTimeStart = startPs,
                        SimTimeEnd = bus.Clock.CurrentTimePs
                    };
                    if (compact) frame.Compact();
                    frames.Add(frame);
                    FrameObserved?.Invoke(frame);
                    curData.Clear(); curKeep.Clear(); curId?.Clear(); curDest?.Clear(); curUser?.Clear();
                }
            }
        }
    }
}
