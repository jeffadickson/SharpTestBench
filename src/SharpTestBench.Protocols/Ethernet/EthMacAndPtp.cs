using System.Numerics;

namespace SharpTestBench.Protocols.Ethernet;

/// <summary>IEEE 1588 Precision Time Protocol (PTP) hardware clock model producing 96-bit ToD and 64-bit relative timestamps using exact <see cref="decimal"/> arithmetic (matching <c>cocotbext.eth.PtpClock</c>).</summary>
public sealed class PtpClock
{
    readonly IProtocolClock? clock;
    readonly IWideVectorPin? tsTodPin;
    readonly IWideVectorPin? tsRelPin;
    readonly IBitPin? ppsPin;
    readonly IBitPin? tsStepPin;

    ulong seconds;
    uint nanoseconds;
    decimal fractionalNs;
    ulong relNs;
    decimal relFractionalNs;

    /// <summary>Creates a PTP hardware clock optionally driving live pins.</summary>
    public PtpClock(
        decimal periodNs = 6.4m,
        IProtocolClock? clock = null,
        IWideVectorPin? tsTodPin = null,
        IWideVectorPin? tsRelPin = null,
        IBitPin? ppsPin = null,
        IBitPin? tsStepPin = null)
    {
        if (periodNs <= 0m) throw new ArgumentOutOfRangeException(nameof(periodNs));
        PeriodNs = periodNs;
        this.clock = clock;
        this.tsTodPin = tsTodPin;
        this.tsRelPin = tsRelPin;
        this.ppsPin = ppsPin;
        this.tsStepPin = tsStepPin;
    }

    /// <summary>Nominal clock period in nanoseconds (e.g. 6.4 ns for 156.25 MHz).</summary>
    public decimal PeriodNs { get; set; }

    /// <summary>Frequency drift offset in parts-per-million (ppm).</summary>
    public decimal DriftPpm { get; set; }

    /// <summary>Whole seconds part of IEEE 1588 ToD.</summary>
    public ulong Seconds => seconds;
    /// <summary>Nanoseconds within the current second (<c>0..999_999_999</c>).</summary>
    public uint Nanoseconds => nanoseconds;
    /// <summary>Sub-nanosecond fractional accumulator (<c>[0, 1)</c>).</summary>
    public decimal FractionalNs => fractionalNs;
    /// <summary>Relative monotonic nanoseconds.</summary>
    public ulong RelativeNanoseconds => relNs;
    /// <summary>True on the clock cycle immediately following a 1-second rollover.</summary>
    public bool Pps { get; private set; }

    /// <summary>96-bit IEEE 1588 Time-of-Day (<c>[95:48] sec | [47:16] ns | [15:0] fns</c>).</summary>
    public BigInteger TsTod96
    {
        get
        {
            ushort fns16 = (ushort)Math.Clamp((int)(fractionalNs * 65536m), 0, 65535);
            return (new BigInteger(seconds) << 48) | (new BigInteger(nanoseconds) << 16) | new BigInteger(fns16);
        }
    }

    /// <summary>64-bit relative PTP timestamp (<c>[63:16] ns | [15:0] fns</c>).</summary>
    public ulong TsRel64
    {
        get
        {
            ushort fns16 = (ushort)Math.Clamp((int)(relFractionalNs * 65536m), 0, 65535);
            return ((relNs & 0xFFFFFFFFFFFFUL) << 16) | fns16;
        }
    }

    /// <summary>Sets the ToD clock to an exact timestamp.</summary>
    public void SetTime(ulong sec, uint ns, decimal fns = 0m)
    {
        if (ns >= 1_000_000_000U) throw new ArgumentOutOfRangeException(nameof(ns));
        seconds = sec;
        nanoseconds = ns;
        fractionalNs = fns;
        UpdatePins(stepped: true);
    }

    /// <summary>Applies a signed step adjustment in nanoseconds to the ToD clock.</summary>
    public void StepTime(decimal deltaNs)
    {
        decimal totalNs = (decimal)seconds * 1_000_000_000m + nanoseconds + fractionalNs + deltaNs;
        if (totalNs < 0m) totalNs = 0m;
        ulong newSec = (ulong)(totalNs / 1_000_000_000m);
        decimal remNs = totalNs - newSec * 1_000_000_000m;
        uint newNs = (uint)decimal.Truncate(remNs);
        seconds = newSec;
        nanoseconds = newNs;
        fractionalNs = remNs - newNs;
        UpdatePins(stepped: true);
    }

    /// <summary>Advances both ToD and relative PTP timestamps by one clock period (including <see cref="DriftPpm"/>).</summary>
    public void StepCycle()
    {
        decimal inc = PeriodNs * (1m + DriftPpm / 1_000_000m);
        decimal totalRel = relFractionalNs + inc;
        ulong relWhole = (ulong)decimal.Truncate(totalRel);
        relNs += relWhole;
        relFractionalNs = totalRel - relWhole;

        decimal totalTod = fractionalNs + inc;
        ulong todWhole = (ulong)decimal.Truncate(totalTod);
        fractionalNs = totalTod - todWhole;
        ulong nsTotal = nanoseconds + todWhole;
        if (nsTotal >= 1_000_000_000UL)
        {
            ulong secWrap = nsTotal / 1_000_000_000UL;
            seconds += secWrap;
            nanoseconds = (uint)(nsTotal % 1_000_000_000UL);
            Pps = true;
        }
        else
        {
            nanoseconds = (uint)nsTotal;
            Pps = false;
        }
        UpdatePins(stepped: false);
    }

    /// <summary>Runs the PTP clock continuously on every rising clock edge until <paramref name="ct"/> is cancelled.</summary>
    public async Task ServeAsync(CancellationToken ct)
    {
        if (clock is null) throw new InvalidOperationException("PtpClock requires an IProtocolClock to run ServeAsync.");
        while (!ct.IsCancellationRequested)
        {
            await clock.RisingEdgeAsync(ct);
            StepCycle();
        }
    }

    void UpdatePins(bool stepped)
    {
        tsTodPin?.WriteBigInt(TsTod96);
        tsRelPin?.WriteUInt64(TsRel64);
        ppsPin?.Write(Pps);
        tsStepPin?.Write(stepped);
    }
}

/// <summary>Generic Ethernet MAC transmit/receive interface over arbitrary-width <see cref="AxiStreamBus"/> with IFG enforcement, FCS handling, and PTP SFD timestamping.</summary>
public sealed class EthMac : IDisposable
{
    readonly AxiStreamBus txBus;
    readonly AxiStreamBus rxBus;
    readonly AxiStreamSource rxSource;
    readonly AxiStreamSink txSink;
    readonly Queue<EthMacFrame> txCaptureQueue = new();
    readonly List<TaskCompletionSource> txWaiters = [];
    bool started;
    readonly CancellationTokenSource internalCts = new();
    Task? txLoop;

    /// <summary>Creates an Ethernet MAC BFM over <paramref name="txBus"/> (MAC TX sink) and <paramref name="rxBus"/> (MAC RX source).</summary>
    public EthMac(
        AxiStreamBus txBus,
        AxiStreamBus rxBus,
        PtpClock? ptpClock = null,
        double speedBps = 10e9,
        int ifgBytes = 12,
        bool enableFcs = true)
    {
        this.txBus = txBus ?? throw new ArgumentNullException(nameof(txBus));
        this.rxBus = rxBus ?? throw new ArgumentNullException(nameof(rxBus));
        PtpClock = ptpClock;
        SpeedBps = speedBps;
        IfgBytes = ifgBytes;
        EnableFcs = enableFcs;
        rxSource = new AxiStreamSource(rxBus);
        txSink = new AxiStreamSink(txBus);
    }

    /// <summary>Optional PTP hardware clock sampled at frame SFD.</summary>
    public PtpClock? PtpClock { get; }
    /// <summary>Configured MAC line rate in bits per second.</summary>
    public double SpeedBps { get; set; }
    /// <summary>Inter-frame gap in bytes (default 12).</summary>
    public int IfgBytes { get; set; }
    /// <summary>When true, appends/validates/strips 4-byte IEEE 802.3 CRC-32 FCS.</summary>
    public bool EnableFcs { get; set; }

    /// <summary>Captured TX timestamp + tag pairs recorded when frames depart <see cref="txBus"/>.</summary>
    public Queue<(ulong Timestamp, ulong Tag)> TxTimestampEvents { get; } = new();

    /// <summary>Drives a received Ethernet frame into the DUT over <c>rxBus</c>, optionally embedding PTP SFD timestamp in <c>tuser</c>.</summary>
    public async Task SendRxAsync(EthMacFrame frame, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        byte[] payload = frame.Data;
        if (EnableFcs)
        {
            int padded = Math.Max(60, payload.Length);
            byte[] withFcs = new byte[padded + 4];
            payload.CopyTo(withFcs);
            uint fcs = EthernetFrame.ComputeCrc32(withFcs.AsSpan(0, padded));
            withFcs[padded] = (byte)(fcs & 0xFF);
            withFcs[padded + 1] = (byte)((fcs >> 8) & 0xFF);
            withFcs[padded + 2] = (byte)((fcs >> 16) & 0xFF);
            withFcs[padded + 3] = (byte)((fcs >> 24) & 0xFF);
            payload = withFcs;
        }
        ulong ptpTs = PtpClock?.TsRel64 ?? frame.PtpTimestamp;
        frame.PtpTimestamp = ptpTs;
        BigInteger userVal = (new BigInteger(ptpTs) << 1) | (frame.Error ? BigInteger.One : BigInteger.Zero);
        var axisFrame = new AxiStreamFrame(payload, user: userVal);
        await rxSource.SendAsync(axisFrame, ct);
        await rxSource.WaitIdleAsync(ct);

        // Enforce IFG byte-time pacing across the AXIS bus width.
        int lanes = Math.Max(1, rxBus.ByteLanes);
        int gapCycles = Math.Max(0, (IfgBytes + lanes - 1) / lanes);
        for (int c = 0; c < gapCycles; c++)
            await rxBus.Clock.RisingEdgeAsync(ct);
    }

    /// <summary>Awaits and returns the next frame transmitted by the DUT on <c>txBus</c>.</summary>
    public async Task<EthMacFrame> RecvTxAsync(CancellationToken ct = default)
    {
        EnsureStarted();
        while (txCaptureQueue.Count == 0)
        {
            ct.ThrowIfCancellationRequested();
            var tcs = new TaskCompletionSource(TaskCreationOptions.None);
            txWaiters.Add(tcs);
            using var reg = ct.CanBeCanceled ? ct.Register(() => tcs.TrySetCanceled(ct)) : default;
            await tcs.Task;
        }
        return txCaptureQueue.Dequeue();
    }

    void EnsureStarted()
    {
        if (started) return;
        started = true;
        txLoop = RunTxCaptureAsync(internalCts.Token);
    }

    async Task RunTxCaptureAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var raw = await txSink.RecvAsync(compact: true, ct);
            byte[] data = raw.Data;
            bool err = raw.User is { Length: > 0 } && (raw.User[^1] & 1) != 0;
            ulong tag = raw.User is { Length: > 0 } ? (ulong)(raw.User[^1] >> 1) : 0UL;
            if (EnableFcs && data.Length >= 4)
            {
                uint exp = EthernetFrame.ComputeCrc32(data.AsSpan(0, data.Length - 4));
                int off = data.Length - 4;
                uint act = (uint)(data[off] | (data[off + 1] << 8) | (data[off + 2] << 16) | (data[off + 3] << 24));
                if (exp != act) err = true;
                else data = data[..^4];
            }
            ulong ts = PtpClock?.TsRel64 ?? raw.SimTimeStart;
            TxTimestampEvents.Enqueue((ts, tag));
            var macFrame = new EthMacFrame(data, err, tag, ts)
            {
                SimTimeStart = raw.SimTimeStart,
                SimTimeEnd = raw.SimTimeEnd
            };
            txCaptureQueue.Enqueue(macFrame);
            var arr = txWaiters.ToArray(); txWaiters.Clear();
            foreach (var w in arr) w.TrySetResult();
        }
    }

    /// <summary>Stops internal transmit and receive tasks.</summary>
    public void Dispose()
    {
        internalCts.Cancel();
        internalCts.Dispose();
        rxSource.Dispose();
        txSink.Dispose();
    }
}

/// <summary>IEEE 802.3 Clause 22 / Clause 45 MDIO bus bundle.</summary>
public sealed class MdioBus
{
    /// <summary>Reference timing clock (or MDC clock source).</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>MDIO management clock (<c>MDC</c>).</summary>
    public required IBitPin Mdc { get; init; }
    /// <summary>MDIO data output driver.</summary>
    public required IBitPin MdioOut { get; init; }
    /// <summary>MDIO sampled data input.</summary>
    public required IBitPin MdioIn { get; init; }
    /// <summary>Optional MDIO tri-state output enable (true when master drives <see cref="MdioOut"/>).</summary>
    public IBitPin? MdioOe { get; init; }
}

/// <summary>IEEE 802.3 MDIO Management Interface master supporting Clause 22 and Clause 45 transactions.</summary>
public sealed class MdioMaster
{
    readonly MdioBus bus;
    readonly int halfCycleTicks;

    /// <summary>Creates an MDIO master bound to <paramref name="bus"/>.</summary>
    public MdioMaster(MdioBus bus, int halfCycleTicks = 1)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        ArgumentOutOfRangeException.ThrowIfLessThan(halfCycleTicks, 1);
        this.halfCycleTicks = halfCycleTicks;
        this.bus.Mdc.Write(false);
        this.bus.MdioOut.Write(true);
        this.bus.MdioOe?.Write(false);
    }

    /// <summary>Executes an IEEE 802.3 Clause 22 MDIO write.</summary>
    public async Task WriteClause22Async(byte phyAddr, byte regAddr, ushort value, CancellationToken ct = default)
    {
        await SendHeaderAsync(0b01, 0b01, phyAddr, regAddr, ct);
        await ShiftBitOutAsync(true, ct);  // TA bit 1
        await ShiftBitOutAsync(false, ct); // TA bit 0
        await ShiftBitsOutAsync(value, 16, ct);
        bus.MdioOe?.Write(false);
        bus.MdioOut.Write(true);
    }

    /// <summary>Executes an IEEE 802.3 Clause 22 MDIO read.</summary>
    public async Task<ushort> ReadClause22Async(byte phyAddr, byte regAddr, CancellationToken ct = default)
    {
        await SendHeaderAsync(0b01, 0b10, phyAddr, regAddr, ct);
        bus.MdioOe?.Write(false);
        bus.MdioOut.Write(true);
        await PulseMdcAsync(ct); // TA turn-around (Z)
        await PulseMdcAsync(ct); // Slave drives 0
        return (ushort)await ShiftBitsInAsync(16, ct);
    }

    /// <summary>Executes a Clause 45 Address cycle (<c>OP=00</c>).</summary>
    public Task AddressClause45Async(byte portAddr, byte devAddr, ushort regAddr, CancellationToken ct = default)
        => Clause45WriteOpAsync(0b00, portAddr, devAddr, regAddr, ct);

    /// <summary>Executes a Clause 45 Write cycle (<c>OP=01</c>).</summary>
    public Task WriteClause45Async(byte portAddr, byte devAddr, ushort value, CancellationToken ct = default)
        => Clause45WriteOpAsync(0b01, portAddr, devAddr, value, ct);

    /// <summary>Executes a Clause 45 Read (<c>OP=11</c>) or Read-and-Increment (<c>OP=10</c>) cycle.</summary>
    public async Task<ushort> ReadClause45Async(byte portAddr, byte devAddr, bool postIncrement = false, CancellationToken ct = default)
    {
        await SendHeaderAsync(0b00, (byte)(postIncrement ? 0b10 : 0b11), portAddr, devAddr, ct);
        bus.MdioOe?.Write(false);
        bus.MdioOut.Write(true);
        await PulseMdcAsync(ct);
        await PulseMdcAsync(ct);
        return (ushort)await ShiftBitsInAsync(16, ct);
    }

    async Task Clause45WriteOpAsync(byte op, byte portAddr, byte devAddr, ushort data16, CancellationToken ct)
    {
        await SendHeaderAsync(0b00, op, portAddr, devAddr, ct);
        await ShiftBitOutAsync(true, ct);
        await ShiftBitOutAsync(false, ct);
        await ShiftBitsOutAsync(data16, 16, ct);
        bus.MdioOe?.Write(false);
        bus.MdioOut.Write(true);
    }

    async Task SendHeaderAsync(byte st, byte op, byte addr1, byte addr2, CancellationToken ct)
    {
        bus.MdioOe?.Write(true);
        for (int i = 0; i < 32; i++) await ShiftBitOutAsync(true, ct); // 32-bit preamble
        await ShiftBitsOutAsync(st, 2, ct);
        await ShiftBitsOutAsync(op, 2, ct);
        await ShiftBitsOutAsync((uint)(addr1 & 0x1F), 5, ct);
        await ShiftBitsOutAsync((uint)(addr2 & 0x1F), 5, ct);
    }

    async Task ShiftBitsOutAsync(uint val, int bits, CancellationToken ct)
    {
        for (int i = bits - 1; i >= 0; i--)
            await ShiftBitOutAsync(((val >> i) & 1U) != 0, ct);
    }

    async Task ShiftBitOutAsync(bool bit, CancellationToken ct)
    {
        bus.MdioOut.Write(bit);
        bus.Mdc.Write(false);
        for (int t = 0; t < halfCycleTicks; t++) await bus.Clock.RisingEdgeAsync(ct);
        bus.Mdc.Write(true);
        for (int t = 0; t < halfCycleTicks; t++) await bus.Clock.RisingEdgeAsync(ct);
        bus.Mdc.Write(false);
    }

    async Task PulseMdcAsync(CancellationToken ct)
    {
        bus.Mdc.Write(false);
        for (int t = 0; t < halfCycleTicks; t++) await bus.Clock.RisingEdgeAsync(ct);
        bus.Mdc.Write(true);
        for (int t = 0; t < halfCycleTicks; t++) await bus.Clock.RisingEdgeAsync(ct);
        bus.Mdc.Write(false);
    }

    async Task<uint> ShiftBitsInAsync(int bits, CancellationToken ct)
    {
        uint acc = 0;
        for (int i = 0; i < bits; i++)
        {
            bus.Mdc.Write(false);
            for (int t = 0; t < halfCycleTicks; t++) await bus.Clock.RisingEdgeAsync(ct);
            bus.Mdc.Write(true);
            for (int t = 0; t < halfCycleTicks; t++) await bus.Clock.RisingEdgeAsync(ct);
            bool b = bus.MdioIn.Read();
            acc = (acc << 1) | (b ? 1U : 0U);
            bus.Mdc.Write(false);
        }
        return acc;
    }
}

/// <summary>Behavioral IEEE 802.3 Clause 22 / Clause 45 MDIO PHY slave register bank.</summary>
public sealed class MdioSlave
{
    readonly IBitPin mdc;
    readonly IBitPin mdioIn;
    readonly IBitPin mdioOut;
    readonly IBitPin? mdioOe;
    readonly IProtocolClock clock;
    readonly Dictionary<(byte Phy, byte Reg), ushort> c22Regs = [];
    readonly Dictionary<(byte Port, byte Dev, ushort Reg), ushort> c45Regs = [];
    readonly Dictionary<(byte Port, byte Dev), ushort> c45CurAddr = [];

    /// <summary>Creates an MDIO slave responder bound to a shared bus (or <see cref="VirtualTriStateDriver"/>).</summary>
    public MdioSlave(IProtocolClock clock, IBitPin mdc, IBitPin mdioIn, IBitPin mdioOut, IBitPin? mdioOe = null)
    {
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.mdc = mdc ?? throw new ArgumentNullException(nameof(mdc));
        this.mdioIn = mdioIn ?? throw new ArgumentNullException(nameof(mdioIn));
        this.mdioOut = mdioOut ?? throw new ArgumentNullException(nameof(mdioOut));
        this.mdioOe = mdioOe;
        this.mdioOe?.Write(false);
    }

    /// <summary>Creates an MDIO slave connected via a <see cref="VirtualTriStateDriver"/>.</summary>
    public MdioSlave(IProtocolClock clock, IBitPin mdc, VirtualTriStateDriver mdioDriver)
        : this(clock, mdc, mdioDriver, mdioDriver, new DriverEnableAdapter(mdioDriver)) { }

    sealed class DriverEnableAdapter(VirtualTriStateDriver drv) : IBitPin
    {
        public bool Read() => drv.DriveEnabled;
        public void Write(bool value) => drv.DriveEnabled = value;
    }

    /// <summary>Reads a Clause 22 register from backing storage.</summary>
    public ushort GetClause22(byte phy, byte reg) => c22Regs.TryGetValue((phy, reg), out ushort v) ? v : (ushort)0;
    /// <summary>Writes a Clause 22 register in backing storage.</summary>
    public void SetClause22(byte phy, byte reg, ushort val) => c22Regs[(phy, reg)] = val;
    /// <summary>Reads a Clause 45 register from backing storage.</summary>
    public ushort GetClause45(byte port, byte dev, ushort reg) => c45Regs.TryGetValue((port, dev, reg), out ushort v) ? v : (ushort)0;
    /// <summary>Writes a Clause 45 register in backing storage.</summary>
    public void SetClause45(byte port, byte dev, ushort reg, ushort val) => c45Regs[(port, dev, reg)] = val;

    /// <summary>Serves MDIO Clause 22 and Clause 45 frames until <paramref name="ct"/> is cancelled.</summary>
    public async Task ServeAsync(CancellationToken ct)
    {
        bool prevMdc = mdc.Read();
        int ones = 0;
        bool inFrame = false;
        int bitIdx = 0;
        byte st = 0, op = 0, a1 = 0, a2 = 0;
        ushort txWord = 0, rxWord = 0;
        bool isRead = false;

        while (!ct.IsCancellationRequested)
        {
            await clock.RisingEdgeAsync(ct);
            bool curMdc = mdc.Read();
            if (!prevMdc && curMdc)
            {
                bool bit = mdioIn.Read();
                if (!inFrame)
                {
                    if (bit) ones++;
                    else if (ones >= 2)
                    {
                        inFrame = true;
                        bitIdx = 1; // ST[1] was 0
                        st = 0; op = 0; a1 = 0; a2 = 0; rxWord = 0; isRead = false;
                        ones = 0;
                    }
                    else ones = 0;
                }
                else
                {
                    if (bitIdx == 1) st = (byte)(bit ? 1 : 0);
                    else if (bitIdx is 2 or 3) op = (byte)((op << 1) | (bit ? 1 : 0));
                    else if (bitIdx is >= 4 and <= 8) a1 = (byte)((a1 << 1) | (bit ? 1 : 0));
                    else if (bitIdx is >= 9 and <= 13) a2 = (byte)((a2 << 1) | (bit ? 1 : 0));
                    else if (bitIdx == 14)
                    {
                        isRead = (st == 0b01 && op == 0b10) || (st == 0b00 && op is 0b10 or 0b11);
                        if (isRead)
                        {
                            txWord = st == 0b01
                                ? GetClause22(a1, a2)
                                : ReadC45WithOp(a1, a2, op == 0b10);
                        }
                    }
                    else if (bitIdx is >= 16 and <= 31)
                    {
                        if (!isRead)
                            rxWord = (ushort)((rxWord << 1) | (bit ? 1 : 0));

                        if (bitIdx == 31)
                        {
                            if (!isRead)
                            {
                                if (st == 0b01 && op == 0b01) SetClause22(a1, a2, rxWord);
                                else if (st == 0b00 && op == 0b00) c45CurAddr[(a1, a2)] = rxWord;
                                else if (st == 0b00 && op == 0b01)
                                {
                                    ushort reg = c45CurAddr.TryGetValue((a1, a2), out ushort r) ? r : (ushort)0;
                                    SetClause45(a1, a2, reg, rxWord);
                                }
                            }
                            inFrame = false;
                            ones = 0;
                        }
                    }
                    bitIdx++;
                }
            }
            else if (prevMdc && !curMdc)
            {
                if (!inFrame)
                {
                    if (isRead)
                    {
                        mdioOe?.Write(false);
                        mdioOut.Write(true);
                        isRead = false;
                    }
                }
                else if (isRead)
                {
                    if (bitIdx == 15)
                    {
                        mdioOe?.Write(true);
                        mdioOut.Write(false); // TA bit 0
                    }
                    else if (bitIdx is >= 16 and <= 31)
                    {
                        int pos = 31 - bitIdx;
                        mdioOe?.Write(true);
                        mdioOut.Write(((txWord >> pos) & 1) != 0);
                    }
                }
            }
            prevMdc = curMdc;
        }
    }

    ushort ReadC45WithOp(byte port, byte dev, bool postInc)
    {
        ushort reg = c45CurAddr.TryGetValue((port, dev), out ushort r) ? r : (ushort)0;
        ushort val = GetClause45(port, dev, reg);
        if (postInc) c45CurAddr[(port, dev)] = (ushort)(reg + 1);
        return val;
    }
}
