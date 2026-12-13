namespace SharpTestBench.Protocols.Ethernet;

/// <summary>IEEE 802.3 MII (4-bit nibble) transmit driver.</summary>
public sealed class MiiSource : IDisposable
{
    readonly IWideVectorPin data;
    readonly IBitPin dv;
    readonly IBitPin? er;
    readonly IProtocolClock clock;
    readonly IBitPin? reset;
    readonly bool resetActiveHigh;
    readonly IBitPin? enable;
    readonly Queue<GmiiFrame> queue = new();
    readonly StreamSignal idleWaiters = new();
    bool active;
    GmiiFrame? currentFrame;
    bool InReset => reset is not null && reset.Read() == resetActiveHigh;
    bool started;
    readonly CancellationTokenSource internalCts = new();
    Task? loopTask;

    /// <summary>Creates an MII source driving 4-bit nibbles on <paramref name="data"/>/<paramref name="dv"/>.</summary>
    public MiiSource(
        IWideVectorPin data,
        IBitPin dv,
        IProtocolClock clock,
        IBitPin? er = null,
        IBitPin? reset = null,
        IBitPin? enable = null,
        bool resetActiveHigh = true)
    {
        this.data = data ?? throw new ArgumentNullException(nameof(data));
        this.dv = dv ?? throw new ArgumentNullException(nameof(dv));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.er = er;
        this.reset = reset;
        this.enable = enable;
        this.resetActiveHigh = resetActiveHigh;
        this.dv.Write(false);
        this.er?.Write(false);
        this.data.WriteUInt64(0);
    }

    /// <summary>Inter-frame gap in byte times (default 12 bytes = 24 MII nibble cycles).</summary>
    public int IfgBytes { get; set; } = 12;

    /// <summary>Number of queued frames.</summary>
    public int Count => queue.Count;
    /// <summary>True when queue is empty.</summary>
    public bool Empty => queue.Count == 0;
    /// <summary>True when no frame is transmitting and queue is empty.</summary>
    public bool Idle => !active && queue.Count == 0;

    /// <summary>Enqueues an MII frame without waiting.</summary>
    public void SendNowait(GmiiFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        EnsureStarted();
        queue.Enqueue(frame);
    }

    /// <summary>Enqueues an MII frame and awaits acceptance into the transmit queue.</summary>
    public Task SendAsync(GmiiFrame frame, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        SendNowait(frame);
        return Task.CompletedTask;
    }

    /// <summary>Drops all queued frames.</summary>
    public void Clear()
    {
        var discarded = queue.ToArray();
        queue.Clear();
        foreach (var frame in discarded) frame.TxComplete?.TrySetCanceled();
        if (Idle) idleWaiters.Pulse();
    }

    /// <summary>Waits until all queued frames have completed transmission.</summary>
    public Task WaitIdleAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
        return Idle ? Task.CompletedTask : idleWaiters.WaitAsync(ct);
    }

    void EnsureStarted()
    {
        ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
        if (started) return;
        started = true;
        loopTask = RunLoopAsync(internalCts.Token);
    }

    async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (InReset)
            {
                dv.Write(false); er?.Write(false); data.WriteUInt64(0);
                active = false;
                var aborted = currentFrame;
                currentFrame = null;
                aborted?.TxComplete?.TrySetCanceled();
                if (Idle) idleWaiters.Pulse();
                await clock.RisingEdgeAsync(ct);
                continue;
            }
            if (queue.Count == 0)
            {
                active = false;
                NotifyIdle();
                await clock.RisingEdgeAsync(ct);
                continue;
            }

            var frame = queue.Dequeue();
            currentFrame = frame;
            frame.SimTimeSfd = 0;
            active = true;
            frame.SimTimeStart = clock.CurrentTimePs;
            for (int i = 0; i < frame.Data.Length; i++)
            {
                byte b = frame.Data[i];
                bool e = i < frame.Error.Length && frame.Error[i];
                if (b == 0xD5 && frame.SimTimeSfd == 0) frame.SimTimeSfd = clock.CurrentTimePs;
                // Low nibble first, then high nibble.
                for (int nib = 0; nib < 2; nib++)
                {
                    while (enable is not null && !enable.Read())
                    {
                        await clock.RisingEdgeAsync(ct);
                        if (InReset) goto ResetFrame;
                    }
                    data.WriteUInt64((ulong)(nib == 0 ? (b & 0xF) : ((b >> 4) & 0xF)));
                    dv.Write(true);
                    er?.Write(e);
                    await clock.RisingEdgeAsync(ct);
                    if (InReset) goto ResetFrame;
                }
            }
            frame.SimTimeEnd = clock.CurrentTimePs;
            dv.Write(false);
            er?.Write(false);
            data.WriteUInt64(0);
            currentFrame = null;
            frame.TxComplete?.TrySetResult(frame);

            for (int g = 0; g < IfgBytes * 2; g++)
            {
                await clock.RisingEdgeAsync(ct);
                if (InReset) goto ResetFrame;
            }
        ResetFrame:
            // Re-enter the reset branch without driving another symbol.
            continue;
        }
    }

    void NotifyIdle()
    {
        if (Idle) idleWaiters.Pulse();
    }

    /// <summary>Stops the MII transmitter task.</summary>
    public void Dispose()
    {
        if (internalCts.IsCancellationRequested) return;
        internalCts.Cancel();
        idleWaiters.Cancel();
        currentFrame?.TxComplete?.TrySetCanceled();
        currentFrame = null;
        active = false;
        Clear();
        internalCts.Dispose();
    }
}

/// <summary>IEEE 802.3 MII (4-bit nibble) receive sink and monitor.</summary>
public sealed class MiiSink : IDisposable
{
    readonly IWideVectorPin data;
    readonly IBitPin dv;
    readonly IBitPin? er;
    readonly IProtocolClock clock;
    readonly IBitPin? reset;
    readonly bool resetActiveHigh;
    readonly IBitPin? enable;
    readonly Queue<GmiiFrame> rxQueue = new();
    readonly StreamSignal waiters = new();
    bool started;
    readonly CancellationTokenSource internalCts = new();
    Task? loopTask;

    /// <summary>Creates an MII sink sampling 4-bit nibbles from <paramref name="data"/>/<paramref name="dv"/>.</summary>
    public MiiSink(
        IWideVectorPin data,
        IBitPin dv,
        IProtocolClock clock,
        IBitPin? er = null,
        IBitPin? reset = null,
        IBitPin? enable = null,
        bool resetActiveHigh = true)
    {
        this.data = data ?? throw new ArgumentNullException(nameof(data));
        this.dv = dv ?? throw new ArgumentNullException(nameof(dv));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.er = er;
        this.reset = reset;
        this.enable = enable;
        this.resetActiveHigh = resetActiveHigh;
    }

    /// <summary>Number of received frames waiting in queue.</summary>
    public int Count => rxQueue.Count;
    /// <summary>True when no received frames are queued.</summary>
    public bool Empty => rxQueue.Count == 0;

    /// <summary>Starts sampling MII cycles immediately.</summary>
    public void Start() => EnsureStarted();

    /// <summary>Attempts to dequeue the next received <see cref="GmiiFrame"/> without waiting.</summary>
    public GmiiFrame? RecvNowait() { EnsureStarted(); return rxQueue.Count > 0 ? rxQueue.Dequeue() : null; }

    /// <summary>Awaits and returns the next received <see cref="GmiiFrame"/>.</summary>
    public async Task<GmiiFrame> RecvAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        EnsureStarted();
        while (rxQueue.Count == 0)
        {
            await waiters.WaitAsync(ct);
            ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
            ct.ThrowIfCancellationRequested();
        }
        return rxQueue.Dequeue();
    }

    /// <summary>Drops all buffered frames.</summary>
    public void Clear() => rxQueue.Clear();

    void EnsureStarted()
    {
        ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
        if (started) return;
        started = true;
        loopTask = RunLoopAsync(internalCts.Token);
    }

    async Task RunLoopAsync(CancellationToken ct)
    {
        var bytes = new List<byte>();
        var errs = new List<bool>();
        bool haveLow = false;
        byte lowNib = 0;
        bool lowErr = false;
        ulong startPs = 0, sfdPs = 0;

        while (!ct.IsCancellationRequested)
        {
            await clock.RisingEdgeAsync(ct);
            if (reset is not null && reset.Read() == resetActiveHigh)
            {
                bytes.Clear(); errs.Clear(); haveLow = false; startPs = sfdPs = 0;
                continue;
            }
            if (enable is not null && !enable.Read()) continue;

            if (dv.Read())
            {
                if (bytes.Count == 0 && !haveLow) startPs = clock.CurrentTimePs;
                byte nib = (byte)(data.ReadUInt64() & 0xFUL);
                bool e = er?.Read() ?? false;
                if (!haveLow)
                {
                    lowNib = nib;
                    lowErr = e;
                    haveLow = true;
                }
                else
                {
                    byte b = (byte)(lowNib | (nib << 4));
                    bytes.Add(b);
                    errs.Add(lowErr || e);
                    if (b == 0xD5 && sfdPs == 0) sfdPs = clock.CurrentTimePs;
                    haveLow = false;
                }
            }
            else if (bytes.Count > 0)
            {
                var frame = new GmiiFrame([.. bytes], [.. errs])
                {
                    SimTimeStart = startPs,
                    SimTimeSfd = sfdPs,
                    SimTimeEnd = clock.CurrentTimePs
                };
                rxQueue.Enqueue(frame);
                bytes.Clear(); errs.Clear(); haveLow = false; sfdPs = 0;
                waiters.Pulse();
            }
        }
    }

    /// <summary>Stops the MII receiver task.</summary>
    public void Dispose()
    {
        if (internalCts.IsCancellationRequested) return;
        internalCts.Cancel();
        waiters.Cancel();
        internalCts.Dispose();
    }
}

/// <summary>IEEE 802.3 MII PHY chip model wrapping RX <see cref="MiiSource"/> and TX <see cref="MiiSink"/> with speed control.</summary>
public sealed class MiiPhy : IDisposable
{
    /// <summary>Receive interface (PHY -&gt; MAC).</summary>
    public MiiSource Rx { get; }
    /// <summary>Transmit interface (MAC -&gt; PHY).</summary>
    public MiiSink Tx { get; }
    /// <summary>Configured link speed in bits/sec (10e6 or 100e6).</summary>
    public double SpeedHz { get; private set; }

    /// <summary>Creates an MII PHY model.</summary>
    public MiiPhy(
        IWideVectorPin txd, IBitPin txEr, IBitPin txEn, IProtocolClock txClk,
        IWideVectorPin rxd, IBitPin rxEr, IBitPin rxDv, IProtocolClock rxClk,
        IBitPin? reset = null, double speed = 100e6, bool resetActiveHigh = true)
    {
        Rx = new MiiSource(rxd, rxDv, rxClk, rxEr, reset, resetActiveHigh: resetActiveHigh);
        Tx = new MiiSink(txd, txEn, txClk, txEr, reset, resetActiveHigh: resetActiveHigh);
        Tx.Start();
        SetSpeed(speed);
    }

    /// <summary>Selects MII speed (10 Mbps or 100 Mbps).</summary>
    public void SetSpeed(double speedHz)
    {
        if (speedHz is not (10e6 or 100e6))
            throw new ArgumentOutOfRangeException(nameof(speedHz), "MII supports 10e6 or 100e6 bps.");
        SpeedHz = speedHz;
    }

    /// <inheritdoc />
    public void Dispose() { Rx.Dispose(); Tx.Dispose(); }
}

/// <summary>IEEE 802.3 GMII (8-bit, with 4-bit MII fallback) transmit driver.</summary>
public sealed class GmiiSource : IDisposable
{
    readonly IWideVectorPin data;
    readonly IBitPin dv;
    readonly IBitPin? er;
    readonly IProtocolClock clock;
    readonly IBitPin? reset;
    readonly bool resetActiveHigh;
    readonly IBitPin? enable;
    readonly IBitPin? miiSelect;
    readonly Queue<GmiiFrame> queue = new();
    readonly StreamSignal idleWaiters = new();
    bool active;
    GmiiFrame? currentFrame;
    bool InReset => reset is not null && reset.Read() == resetActiveHigh;
    bool started;
    readonly CancellationTokenSource internalCts = new();
    Task? loopTask;

    /// <summary>Creates a GMII source driver.</summary>
    public GmiiSource(
        IWideVectorPin data,
        IBitPin dv,
        IProtocolClock clock,
        IBitPin? er = null,
        IBitPin? reset = null,
        IBitPin? enable = null,
        IBitPin? miiSelect = null,
        bool resetActiveHigh = true)
    {
        this.data = data ?? throw new ArgumentNullException(nameof(data));
        this.dv = dv ?? throw new ArgumentNullException(nameof(dv));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.er = er;
        this.reset = reset;
        this.enable = enable;
        this.miiSelect = miiSelect;
        this.resetActiveHigh = resetActiveHigh;
        this.dv.Write(false);
        this.er?.Write(false);
        this.data.WriteUInt64(0);
    }

    /// <summary>Forces 4-bit MII mode when the <c>miiSelect</c> pin is unconnected.</summary>
    public bool MiiMode { get; set; }
    /// <summary>Inter-frame gap in bytes (default 12).</summary>
    public int IfgBytes { get; set; } = 12;
    /// <summary>Queued frame count.</summary>
    public int Count => queue.Count;
    /// <summary>True when queue is empty.</summary>
    public bool Empty => queue.Count == 0;
    /// <summary>True when idle.</summary>
    public bool Idle => !active && queue.Count == 0;

    /// <summary>Enqueues a frame without waiting.</summary>
    public void SendNowait(GmiiFrame frame) { ArgumentNullException.ThrowIfNull(frame); EnsureStarted(); queue.Enqueue(frame); }
    /// <summary>Enqueues a frame.</summary>
    public Task SendAsync(GmiiFrame frame, CancellationToken ct = default) { ct.ThrowIfCancellationRequested(); SendNowait(frame); return Task.CompletedTask; }
    /// <summary>Clears queued frames.</summary>
    public void Clear()
    {
        var discarded = queue.ToArray();
        queue.Clear();
        foreach (var frame in discarded) frame.TxComplete?.TrySetCanceled();
        if (Idle) idleWaiters.Pulse();
    }

    /// <summary>Waits until all queued frames complete transmission.</summary>
    public Task WaitIdleAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
        return Idle ? Task.CompletedTask : idleWaiters.WaitAsync(ct);
    }

    void EnsureStarted() { if (!started) { started = true; loopTask = RunLoopAsync(internalCts.Token); } }

    async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (InReset)
            {
                dv.Write(false); er?.Write(false); data.WriteUInt64(0);
                active = false;
                var aborted = currentFrame;
                currentFrame = null;
                aborted?.TxComplete?.TrySetCanceled();
                if (Idle) idleWaiters.Pulse();
                await clock.RisingEdgeAsync(ct);
                continue;
            }
            if (queue.Count == 0)
            {
                active = false;
                idleWaiters.Pulse();
                await clock.RisingEdgeAsync(ct);
                continue;
            }
            var frame = queue.Dequeue();
            currentFrame = frame;
            frame.SimTimeSfd = 0;
            active = true;
            frame.SimTimeStart = clock.CurrentTimePs;
            bool mii = miiSelect?.Read() ?? MiiMode;

            for (int i = 0; i < frame.Data.Length; i++)
            {
                byte b = frame.Data[i];
                bool e = i < frame.Error.Length && frame.Error[i];
                if (b == 0xD5 && frame.SimTimeSfd == 0) frame.SimTimeSfd = clock.CurrentTimePs;
                if (mii)
                {
                    for (int nib = 0; nib < 2; nib++)
                    {
                        while (enable is not null && !enable.Read())
                        {
                            await clock.RisingEdgeAsync(ct);
                            if (InReset) goto ResetFrame;
                        }
                        data.WriteUInt64((ulong)(nib == 0 ? (b & 0xF) : ((b >> 4) & 0xF)));
                        dv.Write(true); er?.Write(e);
                        await clock.RisingEdgeAsync(ct);
                        if (InReset) goto ResetFrame;
                    }
                }
                else
                {
                    while (enable is not null && !enable.Read())
                    {
                        await clock.RisingEdgeAsync(ct);
                        if (InReset) goto ResetFrame;
                    }
                    data.WriteUInt64(b);
                    dv.Write(true); er?.Write(e);
                    await clock.RisingEdgeAsync(ct);
                    if (InReset) goto ResetFrame;
                }
            }
            frame.SimTimeEnd = clock.CurrentTimePs;
            dv.Write(false); er?.Write(false); data.WriteUInt64(0);
            currentFrame = null;
            frame.TxComplete?.TrySetResult(frame);

            int gapCycles = mii ? IfgBytes * 2 : IfgBytes;
            for (int g = 0; g < gapCycles; g++)
            {
                await clock.RisingEdgeAsync(ct);
                if (InReset) goto ResetFrame;
            }
        ResetFrame:
            // Re-enter the reset branch without driving another symbol.
            continue;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (internalCts.IsCancellationRequested) return;
        internalCts.Cancel();
        idleWaiters.Cancel();
        currentFrame?.TxComplete?.TrySetCanceled();
        currentFrame = null;
        active = false;
        Clear();
        internalCts.Dispose();
    }
}

/// <summary>IEEE 802.3 GMII (8-bit, with 4-bit MII fallback) receive sink.</summary>
public sealed class GmiiSink : IDisposable
{
    readonly IWideVectorPin data;
    readonly IBitPin dv;
    readonly IBitPin? er;
    readonly IProtocolClock clock;
    readonly IBitPin? reset;
    readonly bool resetActiveHigh;
    readonly IBitPin? enable;
    readonly IBitPin? miiSelect;
    readonly Queue<GmiiFrame> rxQueue = new();
    readonly StreamSignal waiters = new();
    bool started;
    readonly CancellationTokenSource internalCts = new();
    Task? loopTask;

    /// <summary>Creates a GMII sink receiver.</summary>
    public GmiiSink(
        IWideVectorPin data,
        IBitPin dv,
        IProtocolClock clock,
        IBitPin? er = null,
        IBitPin? reset = null,
        IBitPin? enable = null,
        IBitPin? miiSelect = null,
        bool resetActiveHigh = true)
    {
        this.data = data ?? throw new ArgumentNullException(nameof(data));
        this.dv = dv ?? throw new ArgumentNullException(nameof(dv));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.er = er;
        this.reset = reset;
        this.enable = enable;
        this.miiSelect = miiSelect;
        this.resetActiveHigh = resetActiveHigh;
    }

    /// <summary>Forces 4-bit MII sampling when <c>miiSelect</c> is unconnected.</summary>
    public bool MiiMode { get; set; }
    /// <summary>Number of received frames in queue.</summary>
    public int Count => rxQueue.Count;
    /// <summary>True when queue is empty.</summary>
    public bool Empty => rxQueue.Count == 0;
    /// <summary>Starts sampling GMII cycles immediately.</summary>
    public void Start() => EnsureStarted();
    /// <summary>Dequeues a frame if available.</summary>
    public GmiiFrame? RecvNowait() { EnsureStarted(); return rxQueue.Count > 0 ? rxQueue.Dequeue() : null; }

    /// <summary>Awaits the next received <see cref="GmiiFrame"/>.</summary>
    public async Task<GmiiFrame> RecvAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        EnsureStarted();
        while (rxQueue.Count == 0)
        {
            await waiters.WaitAsync(ct);
            ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
            ct.ThrowIfCancellationRequested();
        }
        return rxQueue.Dequeue();
    }

    /// <summary>Clears buffered frames.</summary>
    public void Clear() => rxQueue.Clear();

    void EnsureStarted() { if (!started) { started = true; loopTask = RunLoopAsync(internalCts.Token); } }

    async Task RunLoopAsync(CancellationToken ct)
    {
        var bytes = new List<byte>();
        var errs = new List<bool>();
        bool haveLow = false;
        byte lowNib = 0;
        bool lowErr = false;
        ulong startPs = 0, sfdPs = 0;

        while (!ct.IsCancellationRequested)
        {
            await clock.RisingEdgeAsync(ct);
            if (reset is not null && reset.Read() == resetActiveHigh) { bytes.Clear(); errs.Clear(); haveLow = false; startPs = sfdPs = 0; continue; }
            if (enable is not null && !enable.Read()) continue;

            if (dv.Read())
            {
                if (bytes.Count == 0 && !haveLow) startPs = clock.CurrentTimePs;
                bool mii = miiSelect?.Read() ?? MiiMode;
                byte v = (byte)(data.ReadUInt64() & 0xFFUL);
                bool e = er?.Read() ?? false;
                if (mii)
                {
                    if (!haveLow) { lowNib = (byte)(v & 0xF); lowErr = e; haveLow = true; }
                    else
                    {
                        byte b = (byte)(lowNib | ((v & 0xF) << 4));
                        bytes.Add(b); errs.Add(lowErr || e);
                        if (b == 0xD5 && sfdPs == 0) sfdPs = clock.CurrentTimePs;
                        haveLow = false;
                    }
                }
                else
                {
                    bytes.Add(v); errs.Add(e);
                    if (v == 0xD5 && sfdPs == 0) sfdPs = clock.CurrentTimePs;
                }
            }
            else if (bytes.Count > 0)
            {
                rxQueue.Enqueue(new GmiiFrame([.. bytes], [.. errs])
                {
                    SimTimeStart = startPs,
                    SimTimeSfd = sfdPs,
                    SimTimeEnd = clock.CurrentTimePs
                });
                bytes.Clear(); errs.Clear(); haveLow = false; sfdPs = 0;
                waiters.Pulse();
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (internalCts.IsCancellationRequested) return;
        internalCts.Cancel();
        waiters.Cancel();
        internalCts.Dispose();
    }
}

/// <summary>IEEE 802.3 GMII/MII PHY chip model supporting 10M/100M/1G speed switching.</summary>
public sealed class GmiiPhy : IDisposable
{
    /// <summary>Receive interface (PHY -&gt; MAC).</summary>
    public GmiiSource Rx { get; }
    /// <summary>Transmit interface (MAC -&gt; PHY).</summary>
    public GmiiSink Tx { get; }
    /// <summary>Configured link speed in bps (10e6, 100e6, or 1000e6).</summary>
    public double SpeedHz { get; private set; }

    /// <summary>Creates a GMII/MII PHY model.</summary>
    public GmiiPhy(
        IWideVectorPin txd, IBitPin txEr, IBitPin txEn, IProtocolClock gtxClk,
        IWideVectorPin rxd, IBitPin rxEr, IBitPin rxDv, IProtocolClock rxClk,
        IBitPin? reset = null, double speed = 1000e6, bool resetActiveHigh = true)
    {
        Rx = new GmiiSource(rxd, rxDv, rxClk, rxEr, reset, resetActiveHigh: resetActiveHigh);
        Tx = new GmiiSink(txd, txEn, gtxClk, txEr, reset, resetActiveHigh: resetActiveHigh);
        Tx.Start();
        SetSpeed(speed);
    }

    /// <summary>Switches between 1G GMII and 10M/100M MII mode.</summary>
    public void SetSpeed(double speedHz)
    {
        if (speedHz is not (10e6 or 100e6 or 1000e6))
            throw new ArgumentOutOfRangeException(nameof(speedHz), "GMII PHY supports 10e6, 100e6, or 1000e6 bps.");
        SpeedHz = speedHz;
        bool mii = speedHz < 1000e6;
        Rx.MiiMode = mii;
        Tx.MiiMode = mii;
    }

    /// <inheritdoc />
    public void Dispose() { Rx.Dispose(); Tx.Dispose(); }
}

/// <summary>RGMII (Reduced Gigabit MII) transmit driver supporting 1G DDR (rising+falling edges) and 10/100M SDR.</summary>
public sealed class RgmiiSource : IDisposable
{
    readonly IWideVectorPin data;
    readonly IBitPin ctl;
    readonly IProtocolClock clock;
    readonly IBitPin? reset;
    readonly bool resetActiveHigh;
    readonly Queue<GmiiFrame> queue = new();
    readonly StreamSignal idleWaiters = new();
    bool active;
    GmiiFrame? currentFrame;
    bool InReset => reset is not null && reset.Read() == resetActiveHigh;
    bool started;
    readonly CancellationTokenSource internalCts = new();
    Task? loopTask;

    /// <summary>Creates an RGMII source driving 4-bit <paramref name="data"/> and <paramref name="ctl"/>.</summary>
    public RgmiiSource(IWideVectorPin data, IBitPin ctl, IProtocolClock clock, IBitPin? reset = null, bool ddrMode = true, bool resetActiveHigh = true)
    {
        this.data = data ?? throw new ArgumentNullException(nameof(data));
        this.ctl = ctl ?? throw new ArgumentNullException(nameof(ctl));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.reset = reset;
        DdrMode = ddrMode;
        this.resetActiveHigh = resetActiveHigh;
        this.ctl.Write(false);
        this.data.WriteUInt64(0);
    }

    /// <summary>True for 1 Gbps DDR RGMII (both edges); false for 10/100 Mbps SDR.</summary>
    public bool DdrMode { get; set; }
    /// <summary>Inter-frame gap in bytes (default 12).</summary>
    public int IfgBytes { get; set; } = 12;
    /// <summary>Queued frame count.</summary>
    public int Count => queue.Count;
    /// <summary>True when queue is empty.</summary>
    public bool Empty => queue.Count == 0;
    /// <summary>True when idle.</summary>
    public bool Idle => !active && queue.Count == 0;

    /// <summary>Enqueues an RGMII frame without waiting.</summary>
    public void SendNowait(GmiiFrame frame) { ArgumentNullException.ThrowIfNull(frame); EnsureStarted(); queue.Enqueue(frame); }
    /// <summary>Enqueues an RGMII frame.</summary>
    public Task SendAsync(GmiiFrame frame, CancellationToken ct = default) { ct.ThrowIfCancellationRequested(); SendNowait(frame); return Task.CompletedTask; }
    /// <summary>Clears queued frames.</summary>
    public void Clear()
    {
        var discarded = queue.ToArray();
        queue.Clear();
        foreach (var frame in discarded) frame.TxComplete?.TrySetCanceled();
        if (Idle) idleWaiters.Pulse();
    }

    /// <summary>Waits until all queued frames complete transmission.</summary>
    public Task WaitIdleAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
        return Idle ? Task.CompletedTask : idleWaiters.WaitAsync(ct);
    }

    void EnsureStarted() { if (!started) { started = true; loopTask = RunLoopAsync(internalCts.Token); } }

    async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (InReset)
            {
                ctl.Write(false); data.WriteUInt64(0); active = false;
                var aborted = currentFrame;
                currentFrame = null;
                aborted?.TxComplete?.TrySetCanceled();
                if (Idle) idleWaiters.Pulse();
                await clock.RisingEdgeAsync(ct);
                continue;
            }
            if (queue.Count == 0)
            {
                active = false;
                idleWaiters.Pulse();
                await clock.RisingEdgeAsync(ct);
                continue;
            }

            var frame = queue.Dequeue();
            currentFrame = frame;
            frame.SimTimeSfd = 0;
            active = true;
            frame.SimTimeStart = clock.CurrentTimePs;
            for (int i = 0; i < frame.Data.Length; i++)
            {
                byte b = frame.Data[i];
                bool e = i < frame.Error.Length && frame.Error[i];
                if (b == 0xD5 && frame.SimTimeSfd == 0) frame.SimTimeSfd = clock.CurrentTimePs;

                // Rising edge phase: low nibble + tx_en (true).
                data.WriteUInt64((ulong)(b & 0xF));
                ctl.Write(true);
                await clock.RisingEdgeAsync(ct);
                if (InReset) goto ResetFrame;

                // Falling edge phase (1G DDR) or next rising edge (10/100M SDR): high nibble + (tx_en ^ tx_er).
                data.WriteUInt64((ulong)((b >> 4) & 0xF));
                ctl.Write(DdrMode ? (true ^ e) : true);
                await (DdrMode ? clock.FallingEdgeAsync(ct) : clock.RisingEdgeAsync(ct));
                if (InReset) goto ResetFrame;
            }
            frame.SimTimeEnd = clock.CurrentTimePs;
            ctl.Write(false);
            data.WriteUInt64(0);
            currentFrame = null;
            frame.TxComplete?.TrySetResult(frame);

            int gapEdges = DdrMode ? IfgBytes : IfgBytes * 2;
            for (int g = 0; g < gapEdges; g++)
            {
                await clock.RisingEdgeAsync(ct);
                if (InReset) goto ResetFrame;
            }
        ResetFrame:
            // Re-enter the reset branch without driving another symbol.
            continue;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (internalCts.IsCancellationRequested) return;
        internalCts.Cancel();
        idleWaiters.Cancel();
        currentFrame?.TxComplete?.TrySetCanceled();
        currentFrame = null;
        active = false;
        Clear();
        internalCts.Dispose();
    }
}

/// <summary>RGMII receive sink supporting 1G DDR (rising+falling edge sampling) and 10/100M SDR.</summary>
public sealed class RgmiiSink : IDisposable
{
    readonly IWideVectorPin data;
    readonly IBitPin ctl;
    readonly IProtocolClock clock;
    readonly IBitPin? reset;
    readonly bool resetActiveHigh;
    readonly Queue<GmiiFrame> rxQueue = new();
    readonly StreamSignal waiters = new();
    bool started;
    readonly CancellationTokenSource internalCts = new();
    Task? loopTask;

    /// <summary>Creates an RGMII sink.</summary>
    public RgmiiSink(IWideVectorPin data, IBitPin ctl, IProtocolClock clock, IBitPin? reset = null, bool ddrMode = true, bool resetActiveHigh = true)
    {
        this.data = data ?? throw new ArgumentNullException(nameof(data));
        this.ctl = ctl ?? throw new ArgumentNullException(nameof(ctl));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.reset = reset;
        DdrMode = ddrMode;
        this.resetActiveHigh = resetActiveHigh;
    }

    /// <summary>True for 1 Gbps DDR mode; false for 10/100 Mbps SDR mode.</summary>
    public bool DdrMode { get; set; }
    /// <summary>Queued received frame count.</summary>
    public int Count => rxQueue.Count;
    /// <summary>True when queue is empty.</summary>
    public bool Empty => rxQueue.Count == 0;
    /// <summary>Starts sampling RGMII edges immediately.</summary>
    public void Start() => EnsureStarted();
    /// <summary>Dequeues a frame if available.</summary>
    public GmiiFrame? RecvNowait() { EnsureStarted(); return rxQueue.Count > 0 ? rxQueue.Dequeue() : null; }

    /// <summary>Awaits and returns the next received <see cref="GmiiFrame"/>.</summary>
    public async Task<GmiiFrame> RecvAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        EnsureStarted();
        while (rxQueue.Count == 0)
        {
            await waiters.WaitAsync(ct);
            ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
            ct.ThrowIfCancellationRequested();
        }
        return rxQueue.Dequeue();
    }

    /// <summary>Clears buffered frames.</summary>
    public void Clear() => rxQueue.Clear();

    void EnsureStarted() { if (!started) { started = true; loopTask = RunLoopAsync(internalCts.Token); } }

    async Task RunLoopAsync(CancellationToken ct)
    {
        var bytes = new List<byte>();
        var errs = new List<bool>();
        ulong startPs = 0, sfdPs = 0;

        while (!ct.IsCancellationRequested)
        {
            await clock.RisingEdgeAsync(ct);
            if (ResetSample()) continue;

            bool dvRise = ctl.Read();
            byte nibLo = (byte)(data.ReadUInt64() & 0xF);

            if (DdrMode)
            {
                await clock.FallingEdgeAsync(ct);
                if (ResetSample()) continue;
                bool ctlFall = ctl.Read();
                byte nibHi = (byte)(data.ReadUInt64() & 0xF);
                bool err = dvRise ^ ctlFall;
                if (dvRise)
                {
                    if (bytes.Count == 0) startPs = clock.CurrentTimePs;
                    byte b = (byte)(nibLo | (nibHi << 4));
                    bytes.Add(b);
                    errs.Add(err);
                    if (b == 0xD5 && sfdPs == 0) sfdPs = clock.CurrentTimePs;
                }
                else if (bytes.Count > 0)
                {
                    EmitFrame();
                }
            }
            else
            {
                if (dvRise)
                {
                    if (bytes.Count == 0) startPs = clock.CurrentTimePs;
                    await clock.RisingEdgeAsync(ct);
                    if (ResetSample()) continue;
                    bool dvNext = ctl.Read();
                    byte nibHi = (byte)(data.ReadUInt64() & 0xF);
                    if (dvNext)
                    {
                        byte b = (byte)(nibLo | (nibHi << 4));
                        bytes.Add(b);
                        errs.Add(false);
                        if (b == 0xD5 && sfdPs == 0) sfdPs = clock.CurrentTimePs;
                    }
                    else if (bytes.Count > 0) EmitFrame();
                }
                else if (bytes.Count > 0)
                {
                    EmitFrame();
                }
            }
        }

        bool ResetSample()
        {
            if (reset is null || reset.Read() != resetActiveHigh) return false;
            bytes.Clear();
            errs.Clear();
            startPs = sfdPs = 0;
            return true;
        }

        void EmitFrame()
        {
            rxQueue.Enqueue(new GmiiFrame([.. bytes], [.. errs])
            {
                SimTimeStart = startPs,
                SimTimeSfd = sfdPs,
                SimTimeEnd = clock.CurrentTimePs
            });
            bytes.Clear(); errs.Clear(); sfdPs = 0;
            waiters.Pulse();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (internalCts.IsCancellationRequested) return;
        internalCts.Cancel();
        waiters.Cancel();
        internalCts.Dispose();
    }
}

/// <summary>RGMII PHY chip model wrapping RX <see cref="RgmiiSource"/> and TX <see cref="RgmiiSink"/> with 10M/100M/1G speed switching.</summary>
public sealed class RgmiiPhy : IDisposable
{
    /// <summary>Receive interface (PHY -&gt; MAC).</summary>
    public RgmiiSource Rx { get; }
    /// <summary>Transmit interface (MAC -&gt; PHY).</summary>
    public RgmiiSink Tx { get; }
    /// <summary>Configured link speed in bps (10e6, 100e6, or 1000e6).</summary>
    public double SpeedHz { get; private set; }

    /// <summary>Creates an RGMII PHY model.</summary>
    public RgmiiPhy(
        IWideVectorPin txd, IBitPin txCtl, IProtocolClock txClk,
        IWideVectorPin rxd, IBitPin rxCtl, IProtocolClock rxClk,
        IBitPin? reset = null, double speed = 1000e6, bool resetActiveHigh = true)
    {
        Rx = new RgmiiSource(rxd, rxCtl, rxClk, reset, ddrMode: speed >= 1000e6, resetActiveHigh: resetActiveHigh);
        Tx = new RgmiiSink(txd, txCtl, txClk, reset, ddrMode: speed >= 1000e6, resetActiveHigh: resetActiveHigh);
        Tx.Start();
        SetSpeed(speed);
    }

    /// <summary>Selects link speed (10M/100M SDR or 1000M DDR).</summary>
    public void SetSpeed(double speedHz)
    {
        if (speedHz is not (10e6 or 100e6 or 1000e6))
            throw new ArgumentOutOfRangeException(nameof(speedHz));
        SpeedHz = speedHz;
        bool ddr = speedHz >= 1000e6;
        Rx.DdrMode = ddr;
        Tx.DdrMode = ddr;
    }

    /// <inheritdoc />
    public void Dispose() { Rx.Dispose(); Tx.Dispose(); }
}

/// <summary>10GBASE-R XGMII transmit driver supporting 32-bit (4-lane) and 64-bit (8-lane) interfaces with DIC IFG enforcement.</summary>
public sealed class XgmiiSource : IDisposable
{
    readonly IWideVectorPin data;
    readonly IWideVectorPin ctrl;
    readonly IProtocolClock clock;
    readonly IBitPin? reset;
    readonly bool resetActiveHigh;
    readonly IBitPin? enable;
    readonly int lanes;
    readonly Queue<XgmiiFrame> queue = new();
    readonly StreamSignal idleWaiters = new();
    bool active;
    XgmiiFrame? currentFrame;
    bool InReset => reset is not null && reset.Read() == resetActiveHigh;
    bool started;
    readonly CancellationTokenSource internalCts = new();
    Task? loopTask;

    /// <summary>Creates an XGMII source supporting 32-bit or 64-bit <paramref name="data"/> interfaces.</summary>
    public XgmiiSource(
        IWideVectorPin data,
        IWideVectorPin ctrl,
        IProtocolClock clock,
        IBitPin? reset = null,
        IBitPin? enable = null,
        bool resetActiveHigh = true)
    {
        this.data = data ?? throw new ArgumentNullException(nameof(data));
        this.ctrl = ctrl ?? throw new ArgumentNullException(nameof(ctrl));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.reset = reset;
        this.enable = enable;
        this.resetActiveHigh = resetActiveHigh;
        lanes = data.Width / 8;
        if (lanes is not (4 or 8))
            throw new ArgumentException($"XGMII data width must be 32 or 64 bits (was {data.Width}).");
        DriveIdle();
    }

    /// <summary>Target Inter-Frame Gap in bytes (default 12, maintained via Deficit Idle Count).</summary>
    public int IfgBytes { get; set; } = 12;
    /// <summary>Enables IEEE 802.3 Deficit Idle Count lane alignment (lane 0 or lane 4 start in 64-bit mode).</summary>
    public bool EnableDic { get; set; } = true;
    /// <summary>Queued frame count.</summary>
    public int Count => queue.Count;
    /// <summary>True when queue is empty.</summary>
    public bool Empty => queue.Count == 0;
    /// <summary>True when idle.</summary>
    public bool Idle => !active && queue.Count == 0;

    /// <summary>Enqueues an XGMII frame without waiting.</summary>
    public void SendNowait(XgmiiFrame frame) { ArgumentNullException.ThrowIfNull(frame); EnsureStarted(); queue.Enqueue(frame); }
    /// <summary>Enqueues an XGMII frame.</summary>
    public Task SendAsync(XgmiiFrame frame, CancellationToken ct = default) { ct.ThrowIfCancellationRequested(); SendNowait(frame); return Task.CompletedTask; }
    /// <summary>Clears queued frames.</summary>
    public void Clear()
    {
        var discarded = queue.ToArray();
        queue.Clear();
        foreach (var frame in discarded) frame.TxComplete?.TrySetCanceled();
        if (Idle) idleWaiters.Pulse();
    }

    /// <summary>Waits until all queued frames complete transmission.</summary>
    public Task WaitIdleAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
        return Idle ? Task.CompletedTask : idleWaiters.WaitAsync(ct);
    }

    void EnsureStarted() { if (!started) { started = true; loopTask = RunLoopAsync(internalCts.Token); } }

    void DriveIdle()
    {
        ulong d = 0, c = 0;
        for (int l = 0; l < lanes; l++)
        {
            d |= (ulong)XgmiiFrame.CtrlIdle << (l * 8);
            c |= 1UL << l;
        }
        data.WriteUInt64(d);
        ctrl.WriteUInt64(c);
    }

    async Task RunLoopAsync(CancellationToken ct)
    {
        int dic = 0;
        int minNextStartLane = 0;
        int idleRun = IfgBytes;
        int targetIfg = IfgBytes;

        while (!ct.IsCancellationRequested)
        {
            if (InReset)
            {
                DriveIdle();
                active = false;
                var aborted = currentFrame;
                currentFrame = null;
                aborted?.TxComplete?.TrySetCanceled();
                if (Idle) idleWaiters.Pulse();
                dic = 0;
                minNextStartLane = 0;
                idleRun = IfgBytes;
                targetIfg = IfgBytes;
                await clock.RisingEdgeAsync(ct);
                continue;
            }

            if (queue.Count == 0)
            {
                DriveIdle();
                active = false;
                idleRun = IfgBytes;
                targetIfg = IfgBytes;
                idleWaiters.Pulse();
                await clock.RisingEdgeAsync(ct);
                continue;
            }

            var frame = queue.Dequeue();
            currentFrame = frame;
            frame.SimTimeSfd = 0;
            active = true;
            int startLane = (lanes == 8 && EnableDic && minNextStartLane == 4) ? 4 : 0;
            // Ensure at least targetIfg (IfgBytes - dic credit) gap before starting.
            while (idleRun + startLane < targetIfg)
            {
                DriveIdle();
                await clock.RisingEdgeAsync(ct);
                if (InReset) goto ResetFrame;
                idleRun += lanes;
                startLane = 0;
            }

            frame.StartLane = startLane;
            frame.SimTimeStart = clock.CurrentTimePs;
            int pos = 0;
            while (pos < frame.Data.Length)
            {
                while (enable is not null && !enable.Read())
                {
                    await clock.RisingEdgeAsync(ct);
                    if (InReset) goto ResetFrame;
                }
                ulong dWord = 0;
                ulong cWord = 0;
                for (int l = 0; l < lanes; l++)
                {
                    if ((pos == 0 && l < startLane) || pos >= frame.Data.Length)
                    {
                        dWord |= (ulong)XgmiiFrame.CtrlIdle << (l * 8);
                        cWord |= 1UL << l;
                    }
                    else
                    {
                        byte b = frame.Data[pos];
                        bool isCtrl = frame.Ctrl[pos];
                        if (!isCtrl && b == 0xD5 && frame.SimTimeSfd == 0) frame.SimTimeSfd = clock.CurrentTimePs;
                        dWord |= (ulong)b << (l * 8);
                        if (isCtrl) cWord |= 1UL << l;
                        pos++;
                    }
                }
                data.WriteUInt64(dWord);
                ctrl.WriteUInt64(cWord);
                await clock.RisingEdgeAsync(ct);
                if (InReset) goto ResetFrame;
            }
            frame.SimTimeEnd = clock.CurrentTimePs;
            currentFrame = null;
            frame.TxComplete?.TrySetResult(frame);

            int endLane = (startLane + frame.Data.Length) % lanes;
            int trailingIdles = endLane == 0 ? 0 : lanes - endLane;
            idleRun = trailingIdles;

            if (lanes == 8 && EnableDic && IfgBytes is >= 12 and <= 1024)
            {
                XgmiiDicCore.__default.StepDic(dic, frame.Data.Length, IfgBytes, out dic, out int actualIfg, out _);
                minNextStartLane = ((startLane + frame.Data.Length + actualIfg) % 8 == 4) ? 4 : 0;
                targetIfg = actualIfg;
                while (idleRun + minNextStartLane < targetIfg)
                {
                    DriveIdle();
                    await clock.RisingEdgeAsync(ct);
                    if (InReset) goto ResetFrame;
                    idleRun += lanes;
                }
            }
            else
            {
                dic += trailingIdles;
                if (lanes == 8 && EnableDic && dic >= 4 && trailingIdles < IfgBytes)
                {
                    minNextStartLane = 4;
                    dic -= 4;
                }
                else
                {
                    minNextStartLane = 0;
                }
                targetIfg = IfgBytes;
                while (idleRun < IfgBytes - 3)
                {
                    DriveIdle();
                    await clock.RisingEdgeAsync(ct);
                    if (InReset) goto ResetFrame;
                    idleRun += lanes;
                }
            }
        ResetFrame:
            // Re-enter the reset branch without driving another symbol.
            continue;
        }
    }

    internal static (int NextDic, int ActualIfg, int NextStartLane) StepDicVerified(int dic, int frameLen, int nominalIfg)
    {
        XgmiiDicCore.__default.StepDic(dic, frameLen, nominalIfg, out int nextDic, out int actualIfg, out int nextStartLane);
        return (nextDic, actualIfg, nextStartLane);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (internalCts.IsCancellationRequested) return;
        internalCts.Cancel();
        idleWaiters.Cancel();
        currentFrame?.TxComplete?.TrySetCanceled();
        currentFrame = null;
        active = false;
        Clear();
        internalCts.Dispose();
    }
}

/// <summary>10GBASE-R XGMII receive sink supporting 32-bit and 64-bit interfaces with lane-0/4 start alignment.</summary>
public sealed class XgmiiSink : IDisposable
{
    readonly IWideVectorPin data;
    readonly IWideVectorPin ctrl;
    readonly IProtocolClock clock;
    readonly IBitPin? reset;
    readonly bool resetActiveHigh;
    readonly IBitPin? enable;
    readonly int lanes;
    readonly Queue<XgmiiFrame> rxQueue = new();
    readonly StreamSignal waiters = new();
    bool started;
    readonly CancellationTokenSource internalCts = new();
    Task? loopTask;

    /// <summary>Creates an XGMII sink sampling 32-bit or 64-bit <paramref name="data"/>/<paramref name="ctrl"/>.</summary>
    public XgmiiSink(
        IWideVectorPin data,
        IWideVectorPin ctrl,
        IProtocolClock clock,
        IBitPin? reset = null,
        IBitPin? enable = null,
        bool resetActiveHigh = true)
    {
        this.data = data ?? throw new ArgumentNullException(nameof(data));
        this.ctrl = ctrl ?? throw new ArgumentNullException(nameof(ctrl));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.reset = reset;
        this.enable = enable;
        this.resetActiveHigh = resetActiveHigh;
        lanes = data.Width / 8;
        if (lanes is not (4 or 8))
            throw new ArgumentException($"XGMII data width must be 32 or 64 bits (was {data.Width}).");
    }

    /// <summary>Queued received frame count.</summary>
    public int Count => rxQueue.Count;
    /// <summary>True when queue is empty.</summary>
    public bool Empty => rxQueue.Count == 0;
    /// <summary>Starts sampling XGMII cycles immediately.</summary>
    public void Start() => EnsureStarted();
    /// <summary>Dequeues a frame if available.</summary>
    public XgmiiFrame? RecvNowait() { EnsureStarted(); return rxQueue.Count > 0 ? rxQueue.Dequeue() : null; }

    /// <summary>Awaits and returns the next received <see cref="XgmiiFrame"/>.</summary>
    public async Task<XgmiiFrame> RecvAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        EnsureStarted();
        while (rxQueue.Count == 0)
        {
            await waiters.WaitAsync(ct);
            ObjectDisposedException.ThrowIf(internalCts.IsCancellationRequested, this);
            ct.ThrowIfCancellationRequested();
        }
        return rxQueue.Dequeue();
    }

    /// <summary>Clears buffered frames.</summary>
    public void Clear() => rxQueue.Clear();

    void EnsureStarted() { if (!started) { started = true; loopTask = RunLoopAsync(internalCts.Token); } }

    async Task RunLoopAsync(CancellationToken ct)
    {
        var frameData = new List<byte>();
        var frameCtrl = new List<bool>();
        bool inFrame = false;
        int startLane = 0;
        ulong startPs = 0, sfdPs = 0;

        while (!ct.IsCancellationRequested)
        {
            await clock.RisingEdgeAsync(ct);
            if (reset is not null && reset.Read() == resetActiveHigh)
            {
                frameData.Clear(); frameCtrl.Clear(); inFrame = false; startPs = sfdPs = 0;
                continue;
            }
            if (enable is not null && !enable.Read()) continue;

            ulong dWord = data.ReadUInt64();
            ulong cWord = ctrl.ReadUInt64();

            for (int l = 0; l < lanes; l++)
            {
                byte b = (byte)((dWord >> (l * 8)) & 0xFFUL);
                bool c = ((cWord >> l) & 1UL) != 0;

                if (!inFrame)
                {
                    if (c && b == XgmiiFrame.CtrlStart && (l == 0 || (lanes == 8 && l == 4)))
                    {
                        inFrame = true;
                        startLane = l;
                        startPs = clock.CurrentTimePs;
                        sfdPs = 0;
                        frameData.Clear();
                        frameCtrl.Clear();
                        frameData.Add(b);
                        frameCtrl.Add(true);
                    }
                }
                else
                {
                    frameData.Add(b);
                    frameCtrl.Add(c);
                    if (!c && b == 0xD5 && sfdPs == 0) sfdPs = clock.CurrentTimePs;
                    if (c && b == XgmiiFrame.CtrlTerminate)
                    {
                        rxQueue.Enqueue(new XgmiiFrame([.. frameData], [.. frameCtrl], startLane)
                        {
                            SimTimeStart = startPs,
                            SimTimeSfd = sfdPs,
                            SimTimeEnd = clock.CurrentTimePs
                        });
                        inFrame = false;
                        frameData.Clear();
                        frameCtrl.Clear();
                        waiters.Pulse();
                    }
                }
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (internalCts.IsCancellationRequested) return;
        internalCts.Cancel();
        waiters.Cancel();
        internalCts.Dispose();
    }
}
