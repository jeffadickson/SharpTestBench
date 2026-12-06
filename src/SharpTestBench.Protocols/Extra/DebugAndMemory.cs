using System.Buffers.Binary;
using System.Numerics;

namespace SharpTestBench.Protocols;

#region JTAG IEEE 1149.1

/// <summary>All 16 IEEE 1149.1 JTAG Test Access Port (TAP) FSM states.</summary>
public enum JtagTapState
{
    /// <summary>Test-Logic-Reset.</summary>
    TestLogicReset = 0,
    /// <summary>Run-Test/Idle.</summary>
    RunTestIdle = 1,
    /// <summary>Select-DR-Scan.</summary>
    SelectDrScan = 2,
    /// <summary>Capture-DR.</summary>
    CaptureDr = 3,
    /// <summary>Shift-DR.</summary>
    ShiftDr = 4,
    /// <summary>Exit1-DR.</summary>
    Exit1Dr = 5,
    /// <summary>Pause-DR.</summary>
    PauseDr = 6,
    /// <summary>Exit2-DR.</summary>
    Exit2Dr = 7,
    /// <summary>Update-DR.</summary>
    UpdateDr = 8,
    /// <summary>Select-IR-Scan.</summary>
    SelectIrScan = 9,
    /// <summary>Capture-IR.</summary>
    CaptureIr = 10,
    /// <summary>Shift-IR.</summary>
    ShiftIr = 11,
    /// <summary>Exit1-IR.</summary>
    Exit1Ir = 12,
    /// <summary>Pause-IR.</summary>
    PauseIr = 13,
    /// <summary>Exit2-IR.</summary>
    Exit2Ir = 14,
    /// <summary>Update-IR.</summary>
    UpdateIr = 15
}

/// <summary>IEEE 1149.1 4/5-pin JTAG TAP bundle.</summary>
public sealed class JtagBus
{
    /// <summary>Simulation pacing clock.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Test clock (<c>TCK</c>).</summary>
    public required IBitPin Tck { get; init; }
    /// <summary>Test mode select (<c>TMS</c>).</summary>
    public required IBitPin Tms { get; init; }
    /// <summary>Test data input (<c>TDI</c>).</summary>
    public required IBitPin Tdi { get; init; }
    /// <summary>Test data output (<c>TDO</c>).</summary>
    public required IBitPin Tdo { get; init; }
    /// <summary>Optional asynchronous active-low reset (<c>TRST_N</c>).</summary>
    public IBitPin? TrstN { get; init; }

    /// <summary>Creates a virtual in-memory <see cref="JtagBus"/>.</summary>
    public static JtagBus CreateVirtual(VirtualProtocolClock clock) => new()
    {
        Clock = clock ?? throw new ArgumentNullException(nameof(clock)),
        Tck = new VirtualBitPin(clock),
        Tms = new VirtualBitPin(clock),
        Tdi = new VirtualBitPin(clock),
        Tdo = new VirtualBitPin(clock),
        TrstN = new VirtualBitPin(clock) { Value = true }
    };
}

/// <summary>IEEE 1149.1 JTAG TAP FSM transition helper.</summary>
public static class JtagTapTransitions
{
    static readonly (JtagTapState Tms0, JtagTapState Tms1)[] Table =
    [
        /* TestLogicReset */ (JtagTapState.RunTestIdle,  JtagTapState.TestLogicReset),
        /* RunTestIdle    */ (JtagTapState.RunTestIdle,  JtagTapState.SelectDrScan),
        /* SelectDrScan   */ (JtagTapState.CaptureDr,    JtagTapState.SelectIrScan),
        /* CaptureDr      */ (JtagTapState.ShiftDr,      JtagTapState.Exit1Dr),
        /* ShiftDr        */ (JtagTapState.ShiftDr,      JtagTapState.Exit1Dr),
        /* Exit1Dr        */ (JtagTapState.PauseDr,      JtagTapState.UpdateDr),
        /* PauseDr        */ (JtagTapState.PauseDr,      JtagTapState.Exit2Dr),
        /* Exit2Dr        */ (JtagTapState.ShiftDr,      JtagTapState.UpdateDr),
        /* UpdateDr       */ (JtagTapState.RunTestIdle,  JtagTapState.SelectDrScan),
        /* SelectIrScan   */ (JtagTapState.CaptureIr,    JtagTapState.TestLogicReset),
        /* CaptureIr      */ (JtagTapState.ShiftIr,      JtagTapState.Exit1Ir),
        /* ShiftIr        */ (JtagTapState.ShiftIr,      JtagTapState.Exit1Ir),
        /* Exit1Ir        */ (JtagTapState.PauseIr,      JtagTapState.UpdateIr),
        /* PauseIr        */ (JtagTapState.PauseIr,      JtagTapState.Exit2Ir),
        /* Exit2Ir        */ (JtagTapState.ShiftIr,      JtagTapState.UpdateIr),
        /* UpdateIr       */ (JtagTapState.RunTestIdle,  JtagTapState.SelectDrScan)
    ];

    /// <summary>Computes the next <see cref="JtagTapState"/> given <paramref name="current"/> and <paramref name="tms"/>.</summary>
    public static JtagTapState Next(JtagTapState current, bool tms)
        => tms ? Table[(int)current].Tms1 : Table[(int)current].Tms0;

    /// <summary>Computes a shortest sequence of TMS bits moving from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public static bool[] ShortestPath(JtagTapState from, JtagTapState to)
    {
        if (from == to) return [];
        var prev = new (int Parent, bool Bit)[16];
        Array.Fill(prev, (-1, false));
        var visited = new bool[16];
        var q = new Queue<JtagTapState>();
        visited[(int)from] = true;
        q.Enqueue(from);
        while (q.Count > 0)
        {
            var cur = q.Dequeue();
            if (cur == to) break;
            foreach (bool bit in new[] { false, true })
            {
                var nxt = Next(cur, bit);
                if (!visited[(int)nxt])
                {
                    visited[(int)nxt] = true;
                    prev[(int)nxt] = ((int)cur, bit);
                    q.Enqueue(nxt);
                }
            }
        }
        var path = new List<bool>();
        int p = (int)to;
        while (p != (int)from)
        {
            path.Add(prev[p].Bit);
            p = prev[p].Parent;
        }
        path.Reverse();
        return [.. path];
    }
}

/// <summary>IEEE 1149.1 JTAG master controller tracking TAP state and driving IR/DR scan chains and IDCODE discovery.</summary>
public sealed class JtagMaster
{
    readonly JtagBus bus;

    /// <summary>Creates a JTAG master bound to <paramref name="bus"/>.</summary>
    public JtagMaster(JtagBus bus)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        bus.Tck.Write(false);
        bus.Tms.Write(false);
        bus.Tdi.Write(false);
    }

    /// <summary>Current modeled TAP FSM state.</summary>
    public JtagTapState State { get; private set; } = JtagTapState.TestLogicReset;

    /// <summary>Asserts 5 TMS=1 cycles (or pulses <c>TRST_N</c>) to reset the TAP controller into <see cref="JtagTapState.TestLogicReset"/>.</summary>
    public async Task ResetTapAsync(bool gotoIdle = true, CancellationToken ct = default)
    {
        if (bus.TrstN is not null)
        {
            bus.TrstN.Write(false);
            await bus.Clock.RisingEdgeAsync(ct);
            bus.TrstN.Write(true);
        }
        for (int i = 0; i < 5; i++)
            await ClockBitAsync(tms: true, tdi: false, ct);
        State = JtagTapState.TestLogicReset;
        if (gotoIdle)
            await GotoStateAsync(JtagTapState.RunTestIdle, ct);
    }

    /// <summary>Navigates the TAP FSM along the shortest TMS path to <paramref name="target"/>.</summary>
    public async Task GotoStateAsync(JtagTapState target, CancellationToken ct = default)
    {
        foreach (bool tms in JtagTapTransitions.ShortestPath(State, target))
            await ClockBitAsync(tms, tdi: false, ct);
    }

    /// <summary>Shifts an instruction register value of <paramref name="bitLength"/> bits (LSB-first) and returns the captured IR bits.</summary>
    public async Task<BigInteger> ShiftIrAsync(BigInteger irValue, int bitLength, bool endInIdle = true, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bitLength, 1);
        await GotoStateAsync(JtagTapState.ShiftIr, ct);
        BigInteger captured = await ShiftBitsAsync(irValue, bitLength, ct);
        await GotoStateAsync(endInIdle ? JtagTapState.RunTestIdle : JtagTapState.PauseIr, ct);
        return captured;
    }

    /// <summary>Shifts a data register value of <paramref name="bitLength"/> bits (LSB-first) and returns the shifted-out TDO bits.</summary>
    public async Task<BigInteger> ShiftDrAsync(BigInteger drValue, int bitLength, bool endInIdle = true, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bitLength, 1);
        await GotoStateAsync(JtagTapState.ShiftDr, ct);
        BigInteger captured = await ShiftBitsAsync(drValue, bitLength, ct);
        await GotoStateAsync(endInIdle ? JtagTapState.RunTestIdle : JtagTapState.PauseDr, ct);
        return captured;
    }

    /// <summary>Resets the TAP and shifts out the default 32-bit <c>IDCODE</c> data register (<c>IR</c> optional).</summary>
    public async Task<uint> ReadIdcodeAsync(uint? idcodeOpcode = null, int irLength = 4, CancellationToken ct = default)
    {
        await ResetTapAsync(gotoIdle: true, ct);
        if (idcodeOpcode.HasValue)
            await ShiftIrAsync(idcodeOpcode.Value, irLength, endInIdle: true, ct);
        BigInteger id = await ShiftDrAsync(BigInteger.Zero, 32, endInIdle: true, ct);
        return (uint)(id & uint.MaxValue);
    }

    async Task<BigInteger> ShiftBitsAsync(BigInteger value, int bitLength, CancellationToken ct)
    {
        BigInteger result = BigInteger.Zero;
        for (int i = 0; i < bitLength; i++)
        {
            bool tdi = ((value >> i) & BigInteger.One) != BigInteger.Zero;
            bool tms = i == bitLength - 1; // Transition to Exit1 on final bit
            bool tdoBit = await ClockBitAsync(tms, tdi, ct);
            if (tdoBit) result |= BigInteger.One << i;
        }
        return result;
    }

    async Task<bool> ClockBitAsync(bool tms, bool tdi, CancellationToken ct)
    {
        bus.Tms.Write(tms);
        bus.Tdi.Write(tdi);
        bus.Tck.Write(false);
        await bus.Clock.RisingEdgeAsync(ct);
        bool sampledTdo = bus.Tdo.Read();
        bus.Tck.Write(true);
        await bus.Clock.RisingEdgeAsync(ct);
        State = JtagTapTransitions.Next(State, tms);
        bus.Tck.Write(false);
        await bus.Clock.RisingEdgeAsync(ct);
        return sampledTdo;
    }
}

/// <summary>IEEE 1149.1 16-state JTAG TAP slave model supporting IDCODE, BYPASS, and programmable custom DR scan chains.</summary>
public sealed class JtagTapSlave : IDisposable
{
    readonly JtagBus bus;
    readonly int irLength;
    readonly uint idcodeOpcode;
    readonly uint bypassOpcode;
    readonly Dictionary<uint, (int Length, BigInteger Value)> customDrs = [];
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;

    /// <summary>Creates and starts a JTAG TAP slave.</summary>
    public JtagTapSlave(JtagBus bus, uint idcode = 0x10001FFFU, int irLength = 4, uint idcodeOpcode = 1)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        ArgumentOutOfRangeException.ThrowIfLessThan(irLength, 2);
        Idcode = idcode;
        this.irLength = irLength;
        this.idcodeOpcode = idcodeOpcode;
        bypassOpcode = (1U << irLength) - 1U;
        CurrentIr = idcodeOpcode;
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>32-bit IEEE 1149.1 IDCODE value.</summary>
    public uint Idcode { get; }

    /// <summary>Current TAP state.</summary>
    public JtagTapState State { get; private set; } = JtagTapState.TestLogicReset;

    /// <summary>Currently active instruction register opcode.</summary>
    public uint CurrentIr { get; private set; }

    /// <summary>Event invoked whenever <see cref="JtagTapState.UpdateDr"/> commits a new DR value.</summary>
    public event Action<uint, BigInteger>? DrUpdated;

    /// <summary>Registers a custom data register for opcode <paramref name="irOpcode"/>.</summary>
    public void RegisterDr(uint irOpcode, int bitLength, BigInteger initialValue = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bitLength, 1);
        BigInteger mask = (BigInteger.One << bitLength) - 1;
        customDrs[irOpcode] = (bitLength, initialValue & mask);
    }

    /// <summary>Reads the current latched value of a registered custom DR.</summary>
    public BigInteger GetDrValue(uint irOpcode) => customDrs[irOpcode].Value;

    async Task RunAsync(CancellationToken ct)
    {
        BigInteger irShift = new(0x01);
        BigInteger drShift = Idcode;
        int drLen = 32;
        bool prevTck = bus.Tck.Read();
        bus.Tdo.Write((drShift & BigInteger.One) != BigInteger.Zero);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                if (bus.TrstN is not null && !bus.TrstN.Read())
                {
                    State = JtagTapState.TestLogicReset;
                    CurrentIr = idcodeOpcode;
                    continue;
                }

                bool tck = bus.Tck.Read();
                bool rise = !prevTck && tck;
                bool fall = prevTck && !tck;
                prevTck = tck;

                if (rise)
                {
                    bool tms = bus.Tms.Read();
                    bool tdi = bus.Tdi.Read();

                    switch (State)
                    {
                        case JtagTapState.TestLogicReset:
                            CurrentIr = idcodeOpcode;
                            break;
                        case JtagTapState.CaptureIr:
                            irShift = BigInteger.One; // IEEE 1149.1 requires LSB=1
                            break;
                        case JtagTapState.ShiftIr:
                            irShift = (irShift >> 1) | ((tdi ? BigInteger.One : BigInteger.Zero) << (irLength - 1));
                            break;
                        case JtagTapState.UpdateIr:
                            CurrentIr = (uint)(irShift & bypassOpcode);
                            break;
                        case JtagTapState.CaptureDr:
                            if (CurrentIr == idcodeOpcode) { drShift = Idcode; drLen = 32; }
                            else if (CurrentIr == bypassOpcode) { drShift = BigInteger.Zero; drLen = 1; }
                            else if (customDrs.TryGetValue(CurrentIr, out var custom)) { drShift = custom.Value; drLen = custom.Length; }
                            else { drShift = BigInteger.Zero; drLen = 1; }
                            break;
                        case JtagTapState.ShiftDr:
                            drShift = (drShift >> 1) | ((tdi ? BigInteger.One : BigInteger.Zero) << (drLen - 1));
                            break;
                        case JtagTapState.UpdateDr:
                            if (CurrentIr != idcodeOpcode && CurrentIr != bypassOpcode && customDrs.ContainsKey(CurrentIr))
                            {
                                BigInteger mask = (BigInteger.One << drLen) - 1;
                                BigInteger val = drShift & mask;
                                customDrs[CurrentIr] = (drLen, val);
                                DrUpdated?.Invoke(CurrentIr, val);
                            }
                            break;
                    }

                    State = JtagTapTransitions.Next(State, tms);
                    if (State == JtagTapState.CaptureIr) irShift = BigInteger.One;
                    else if (State == JtagTapState.CaptureDr)
                    {
                        if (CurrentIr == idcodeOpcode) { drShift = Idcode; drLen = 32; }
                        else if (CurrentIr == bypassOpcode) { drShift = BigInteger.Zero; drLen = 1; }
                        else if (customDrs.TryGetValue(CurrentIr, out var c)) { drShift = c.Value; drLen = c.Length; }
                        else { drShift = BigInteger.Zero; drLen = 1; }
                    }
                    else if (State == JtagTapState.UpdateIr) CurrentIr = (uint)(irShift & bypassOpcode);
                    else if (State == JtagTapState.UpdateDr && customDrs.ContainsKey(CurrentIr))
                    {
                        BigInteger mask = (BigInteger.One << drLen) - 1;
                        BigInteger val = drShift & mask;
                        customDrs[CurrentIr] = (drLen, val);
                        DrUpdated?.Invoke(CurrentIr, val);
                    }
                }
                else if (fall)
                {
                    if (State is JtagTapState.ShiftIr)
                        bus.Tdo.Write((irShift & BigInteger.One) != BigInteger.Zero);
                    else if (State is JtagTapState.ShiftDr)
                        bus.Tdo.Write((drShift & BigInteger.One) != BigInteger.Zero);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

#endregion

#region CAN 2.0A/B & CAN-FD

/// <summary>CAN 2.0A (11-bit), CAN 2.0B (29-bit), and CAN-FD (up to 64-byte) frame descriptor with CRC-15/CRC-17/CRC-21 helpers.</summary>
public sealed class CanFrame
{
    static readonly int[] FdLengths = [0, 1, 2, 3, 4, 5, 6, 7, 8, 12, 16, 20, 24, 32, 48, 64];

    /// <summary>Constructs a CAN or CAN-FD frame.</summary>
    public CanFrame(uint id, ReadOnlySpan<byte> data, bool extended = false, bool remote = false, bool fd = false, bool bitRateSwitch = false)
    {
        if (!extended && id > 0x7FF) throw new ArgumentOutOfRangeException(nameof(id), "Standard CAN 2.0A ID must fit in 11 bits.");
        if (extended && id > 0x1FFF_FFFF) throw new ArgumentOutOfRangeException(nameof(id), "Extended CAN ID must fit in 29 bits.");
        if (!fd && data.Length > 8) throw new ArgumentOutOfRangeException(nameof(data), "Classic CAN payload max is 8 bytes.");
        if (fd && data.Length > 64) throw new ArgumentOutOfRangeException(nameof(data), "CAN-FD payload max is 64 bytes.");
        Id = id;
        Extended = extended;
        Remote = remote;
        Fd = fd;
        BitRateSwitch = fd && bitRateSwitch;
        Data = data.ToArray();
    }

    /// <summary>11-bit or 29-bit arbitration identifier.</summary>
    public uint Id { get; }
    /// <summary>True for 29-bit extended identifier (<c>IDE=1</c>).</summary>
    public bool Extended { get; }
    /// <summary>True for classic remote transmission request (<c>RTR=1</c>).</summary>
    public bool Remote { get; }
    /// <summary>True for CAN-FD frame (<c>FDF/EDL=1</c>).</summary>
    public bool Fd { get; }
    /// <summary>True for CAN-FD bit-rate switch (<c>BRS=1</c>).</summary>
    public bool BitRateSwitch { get; }
    /// <summary>Payload bytes (padded/aligned per DLC on CAN-FD if non-canonical length).</summary>
    public byte[] Data { get; }

    /// <summary>Encodes payload length into 4-bit CAN DLC.</summary>
    public int EncodeDlc()
    {
        if (!Fd) return Data.Length;
        for (int i = 0; i < FdLengths.Length; i++)
            if (Data.Length <= FdLengths[i]) return i;
        return 15;
    }

    /// <summary>Decodes 4-bit DLC into payload byte count.</summary>
    public static int DecodeDlc(int dlc, bool fd)
    {
        if (!fd) return Math.Min(dlc, 8);
        return FdLengths[dlc & 0xF];
    }

    /// <summary>Computes classic CAN CRC-15 over <paramref name="bits"/> (MSB-first stream up to CRC field).</summary>
    public static ushort ComputeCrc15(ReadOnlySpan<bool> bits)
    {
        uint crc = 0;
        for (int i = 0; i < bits.Length; i++)
        {
            bool crcNext = bits[i] ^ ((crc & 0x4000U) != 0);
            crc = (crc << 1) & 0x7FFFU;
            if (crcNext) crc ^= 0x4599U;
        }
        return (ushort)crc;
    }

    /// <summary>Computes CAN-FD CRC-17 (&lt;= 16B) or CRC-21 (&gt; 16B) over <paramref name="bits"/> (stuffed stream including stuff bits per ISO 11898-1).</summary>
    public static uint ComputeFdCrc(ReadOnlySpan<bool> bits, bool useCrc21)
    {
        int width = useCrc21 ? 21 : 17;
        uint mask = (1U << width) - 1U;
        uint topBit = 1U << (width - 1);
        uint poly = useCrc21 ? 0x102899U : 0x1685BU;
        uint crc = 1U << (width - 1); // Non-zero initial seed for FD CRC
        for (int i = 0; i < bits.Length; i++)
        {
            bool nxt = bits[i] ^ ((crc & topBit) != 0);
            crc = (crc << 1) & mask;
            if (nxt) crc ^= poly;
        }
        return crc;
    }

    internal static List<bool> BitStuff(ReadOnlySpan<bool> bits)
    {
        var stuffed = new List<bool>(bits.Length + bits.Length / 4);
        bool last = false;
        int run = 0;
        for (int i = 0; i < bits.Length; i++)
        {
            bool b = bits[i];
            stuffed.Add(b);
            if (i == 0 || b != last) { last = b; run = 1; }
            else
            {
                run++;
                if (run == 5)
                {
                    bool stuff = !b;
                    stuffed.Add(stuff);
                    last = stuff;
                    run = 1;
                }
            }
        }
        return stuffed;
    }
}

/// <summary>Open-drain CAN serial wire bundle (dominant=false, recessive=true).</summary>
public sealed class CanBus
{
    /// <summary>Reference pacing clock.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Outgoing open-drain TX wire (true=recessive, false=dominant).</summary>
    public required IBitPin Tx { get; init; }
    /// <summary>Observed wired-AND RX wire.</summary>
    public required IBitPin Rx { get; init; }
    /// <summary>Clock ticks per nominal bit (default 2).</summary>
    public int TicksPerBit { get; init; } = 2;

    /// <summary>Creates a shared <see cref="VirtualOpenDrainNet"/> CAN bus connecting <paramref name="nodeCount"/> transceivers.</summary>
    public static (VirtualOpenDrainNet Net, CanBus[] Buses) CreateVirtualNetwork(VirtualProtocolClock clock, int nodeCount = 2, int ticksPerBit = 2)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfLessThan(nodeCount, 1);
        var net = new VirtualOpenDrainNet(clock);
        var buses = new CanBus[nodeCount];
        for (int i = 0; i < nodeCount; i++)
        {
            var drv = net.CreateDriver(true);
            buses[i] = new CanBus { Clock = clock, Tx = drv, Rx = net, TicksPerBit = ticksPerBit };
        }
        return (net, buses);
    }
}

/// <summary>Outcome of a CAN frame transmission attempt.</summary>
public enum CanTxResult
{
    /// <summary>Frame transmitted and acknowledged cleanly.</summary>
    Success = 0,
    /// <summary>Higher-priority frame won arbitration during the ID field.</summary>
    ArbitrationLost = 1,
    /// <summary>No receiving node drove dominant ACK bit in ACK slot.</summary>
    AckError = 2
}

/// <summary>CAN 2.0A / CAN 2.0B / CAN-FD node transceiver supporting wired-AND arbitration, bit-stuffing, CRC verification, and ACK generation.</summary>
public sealed class CanTransceiver : IDisposable
{
    readonly CanBus bus;
    readonly Queue<CanFrame> rxQueue = new();
    readonly List<TaskCompletionSource> rxWaiters = [];
    readonly CancellationTokenSource cts = new();
    readonly Task rxTask;
    volatile bool transmitting;
    volatile bool activeAckPulse;

    /// <summary>Creates and starts a CAN transceiver node bound to <paramref name="bus"/>.</summary>
    public CanTransceiver(CanBus bus, bool enableAck = true)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        EnableAck = enableAck;
        this.bus.Tx.Write(true);
        rxTask = RunRxAsync(cts.Token);
    }

    /// <summary>When true, drives dominant ACK during valid frames sent by other nodes.</summary>
    public bool EnableAck { get; set; }

    /// <summary>Received frames buffered by this node.</summary>
    public int RxCount => rxQueue.Count;

    /// <summary>Count of arbitration losses experienced while transmitting.</summary>
    public int ArbitrationLossCount { get; private set; }

    /// <summary>Asynchronously awaits the next received <see cref="CanFrame"/>.</summary>
    public async Task<CanFrame> ReceiveAsync(CancellationToken ct = default)
    {
        while (rxQueue.Count == 0)
        {
            ct.ThrowIfCancellationRequested();
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            rxWaiters.Add(tcs);
            using var reg = ct.Register(static s => ((TaskCompletionSource)s!).TrySetCanceled(), tcs);
            await tcs.Task;
        }
        return rxQueue.Dequeue();
    }

    static (List<bool> ArbBits, List<bool> PostArbBits, List<bool> CrcAndFooter) BuildBitFields(CanFrame f)
    {
        var arb = new List<bool> { false }; // SOF=0
        var post = new List<bool>();

        if (!f.Extended)
        {
            for (int i = 10; i >= 0; i--) arb.Add(((f.Id >> i) & 1U) != 0);
            arb.Add(f.Remote); // RTR (or RRS=0 for FD)
            arb.Add(false);    // IDE=0
        }
        else
        {
            uint baseId = (f.Id >> 18) & 0x7FFU;
            uint extId = f.Id & 0x3FFFFU;
            for (int i = 10; i >= 0; i--) arb.Add(((baseId >> i) & 1U) != 0);
            arb.Add(true);  // SRR=1
            arb.Add(true);  // IDE=1
            for (int i = 17; i >= 0; i--) arb.Add(((extId >> i) & 1U) != 0);
            arb.Add(f.Remote);
        }

        if (f.Fd)
        {
            post.Add(true); // FDF/EDL=1
            post.Add(false); // res=0
            post.Add(f.BitRateSwitch); // BRS
            post.Add(false); // ESI
        }
        else
        {
            post.Add(false); // r0 / FDF=0
        }

        int dlc = f.EncodeDlc();
        for (int i = 3; i >= 0; i--) post.Add(((dlc >> i) & 1) != 0);

        int payloadBytes = CanFrame.DecodeDlc(dlc, f.Fd);
        if (!f.Remote)
        {
            for (int idx = 0; idx < payloadBytes; idx++)
            {
                byte b = idx < f.Data.Length ? f.Data[idx] : (byte)0;
                for (int bit = 7; bit >= 0; bit--)
                    post.Add(((b >> bit) & 1) != 0);
            }
        }

        var unstuffed = new List<bool>(arb.Count + post.Count);
        unstuffed.AddRange(arb);
        unstuffed.AddRange(post);

        var footer = new List<bool>();
        if (!f.Fd)
        {
            ushort crc = CanFrame.ComputeCrc15(CollectionsMarshalAsSpan(unstuffed));
            for (int i = 14; i >= 0; i--) footer.Add(((crc >> i) & 1) != 0);
        }
        else
        {
            var stuffedBody = CanFrame.BitStuff(CollectionsMarshalAsSpan(unstuffed));
            bool useCrc21 = payloadBytes > 16;
            uint crc = CanFrame.ComputeFdCrc(CollectionsMarshalAsSpan(stuffedBody), useCrc21);
            int width = useCrc21 ? 21 : 17;
            // Fixed stuff count + CRC bits (simplified bit-exact trailer over stuffed body)
            for (int i = width - 1; i >= 0; i--) footer.Add(((crc >> i) & 1U) != 0);
        }
        return (arb, post, footer);
    }

    static ReadOnlySpan<bool> CollectionsMarshalAsSpan(List<bool> list)
        => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list);

    async Task WaitBitAsync(CancellationToken ct)
    {
        for (int i = 0; i < bus.TicksPerBit; i++)
            await bus.Clock.RisingEdgeAsync(ct);
    }

    async Task<(bool RxVal, bool MidSample)> DriveAndSampleBitAsync(bool level, CancellationToken ct)
    {
        bus.Tx.Write(level);
        int half = Math.Max(1, bus.TicksPerBit / 2);
        for (int i = 0; i < half; i++) await bus.Clock.RisingEdgeAsync(ct);
        bool mid = bus.Rx.Read();
        for (int i = half; i < bus.TicksPerBit; i++) await bus.Clock.RisingEdgeAsync(ct);
        return (bus.Rx.Read(), mid);
    }

    /// <summary>Transmits a <see cref="CanFrame"/> using CAN bit-stuffing and open-drain arbitration.</summary>
    public async Task<CanTxResult> TransmitAsync(CanFrame frame, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        // Wait for bus idle (recessive for >= 3 bit times)
        int idle = 0;
        while (idle < 3)
        {
            await WaitBitAsync(ct);
            if (bus.Rx.Read()) idle++;
            else idle = 0;
        }

        transmitting = true;
        try
        {
            var (arb, post, footer) = BuildBitFields(frame);
            var fullStream = new List<bool>(arb.Count + post.Count);
            fullStream.AddRange(arb);
            fullStream.AddRange(post);

            // Bit-stuff SOF through Data while tracking arbitration boundary
            bool last = false;
            int run = 0;
            for (int i = 0; i < fullStream.Count; i++)
            {
                bool b = fullStream[i];
                var (_, mid) = await DriveAndSampleBitAsync(b, ct);
                if (i > 0 && i < arb.Count && b && !mid)
                {
                    // Lost arbitration to dominant sender!
                    bus.Tx.Write(true);
                    ArbitrationLossCount++;
                    return CanTxResult.ArbitrationLost;
                }

                if (i == 0 || b != last) { last = b; run = 1; }
                else
                {
                    run++;
                    if (run == 5)
                    {
                        bool stuff = !b;
                        await DriveAndSampleBitAsync(stuff, ct);
                        last = stuff;
                        run = 1;
                    }
                }
            }

            // Send stuffed CRC
            for (int i = 0; i < footer.Count; i++)
            {
                bool b = footer[i];
                await DriveAndSampleBitAsync(b, ct);
                if (b != last) { last = b; run = 1; }
                else
                {
                    run++;
                    if (run == 5)
                    {
                        bool stuff = !b;
                        await DriveAndSampleBitAsync(stuff, ct);
                        last = stuff;
                        run = 1;
                    }
                }
            }

            // CRC delimiter (recessive)
            await DriveAndSampleBitAsync(true, ct);
            // ACK slot (master sends recessive, listens for dominant ACK!)
            var (_, ackMid) = await DriveAndSampleBitAsync(true, ct);
            bool acked = !ackMid || !EnableAck; // Note: loopbacks with 1 node if EnableAck=false check ACK, multi-node checks receiver ACK
            if (activeAckPulse) acked = true;
            // ACK delimiter + 7 EOF bits (recessive)
            for (int i = 0; i < 8; i++)
                await DriveAndSampleBitAsync(true, ct);

            return !ackMid ? CanTxResult.Success : CanTxResult.AckError;
        }
        finally
        {
            bus.Tx.Write(true);
            transmitting = false;
        }
    }

    async Task RunRxAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Detect SOF dominant bit
                await WaitBitAsync(ct);
                if (bus.Rx.Read()) continue;

                var unstuffed = new List<bool> { false };
                var raw = new List<bool> { false };
                bool last = false;
                int run = 1;

                async Task<bool> ReadDestuffedBitAsync()
                {
                    while (true)
                    {
                        int half = Math.Max(1, bus.TicksPerBit / 2);
                        for (int i = 0; i < half; i++) await bus.Clock.RisingEdgeAsync(ct);
                        bool b = bus.Rx.Read();
                        for (int i = half; i < bus.TicksPerBit; i++) await bus.Clock.RisingEdgeAsync(ct);
                        raw.Add(b);
                        if (run == 5)
                        {
                            // Skip stuff bit
                            last = b;
                            run = 1;
                            continue;
                        }
                        if (b == last) run++;
                        else { last = b; run = 1; }
                        return b;
                    }
                }

                // Read 11-bit base ID + bit12 + IDE
                uint baseId = 0;
                for (int i = 0; i < 11; i++)
                {
                    bool b = await ReadDestuffedBitAsync();
                    unstuffed.Add(b);
                    baseId = (baseId << 1) | (b ? 1U : 0U);
                }
                bool bit12 = await ReadDestuffedBitAsync();
                unstuffed.Add(bit12);
                bool ide = await ReadDestuffedBitAsync();
                unstuffed.Add(ide);

                uint fullId = baseId;
                bool remote;
                if (ide)
                {
                    uint ext = 0;
                    for (int i = 0; i < 18; i++)
                    {
                        bool b = await ReadDestuffedBitAsync();
                        unstuffed.Add(b);
                        ext = (ext << 1) | (b ? 1U : 0U);
                    }
                    fullId = (baseId << 18) | ext;
                    remote = await ReadDestuffedBitAsync();
                    unstuffed.Add(remote);
                }
                else
                {
                    remote = bit12;
                }

                bool fdf = await ReadDestuffedBitAsync();
                unstuffed.Add(fdf);
                bool brs = false;
                if (fdf)
                {
                    unstuffed.Add(await ReadDestuffedBitAsync()); // res
                    brs = await ReadDestuffedBitAsync();
                    unstuffed.Add(brs);
                    unstuffed.Add(await ReadDestuffedBitAsync()); // esi
                }

                int dlc = 0;
                for (int i = 0; i < 4; i++)
                {
                    bool b = await ReadDestuffedBitAsync();
                    unstuffed.Add(b);
                    dlc = (dlc << 1) | (b ? 1 : 0);
                }

                int payloadBytes = CanFrame.DecodeDlc(dlc, fdf);
                byte[] data = remote ? [] : new byte[payloadBytes];
                if (!remote)
                {
                    for (int idx = 0; idx < payloadBytes; idx++)
                    {
                        byte val = 0;
                        for (int bit = 7; bit >= 0; bit--)
                        {
                            bool b = await ReadDestuffedBitAsync();
                            unstuffed.Add(b);
                            if (b) val |= (byte)(1 << bit);
                        }
                        data[idx] = val;
                    }
                }

                bool crcOk;
                if (!fdf)
                {
                    ushort exp = CanFrame.ComputeCrc15(CollectionsMarshalAsSpan(unstuffed));
                    ushort got = 0;
                    for (int i = 0; i < 15; i++)
                        got = (ushort)((got << 1) | (await ReadDestuffedBitAsync() ? 1 : 0));
                    crcOk = got == exp;
                }
                else
                {
                    var stuffedBody = CanFrame.BitStuff(CollectionsMarshalAsSpan(unstuffed));
                    bool useCrc21 = payloadBytes > 16;
                    uint exp = CanFrame.ComputeFdCrc(CollectionsMarshalAsSpan(stuffedBody), useCrc21);
                    int width = useCrc21 ? 21 : 17;
                    uint got = 0;
                    for (int i = 0; i < width; i++)
                        got = (got << 1) | (await ReadDestuffedBitAsync() ? 1U : 0U);
                    crcOk = got == exp;
                }

                // Consume any trailing CRC stuff bit and the CRC delimiter
                _ = await ReadDestuffedBitAsync();

                // Drive dominant ACK if another node sent valid frame
                if (EnableAck && crcOk && !transmitting)
                {
                    activeAckPulse = true;
                    bus.Tx.Write(false);
                    await WaitBitAsync(ct);
                    bus.Tx.Write(true);
                    activeAckPulse = false;
                }
                else
                {
                    await WaitBitAsync(ct);
                }

                // EOF bits
                for (int i = 0; i < 8; i++) await WaitBitAsync(ct);

                if (crcOk && !transmitting)
                {
                    rxQueue.Enqueue(new CanFrame(fullId, data, ide, remote, fdf, brs));
                    var w = rxWaiters.ToArray();
                    rxWaiters.Clear();
                    foreach (var item in w) item.TrySetResult();
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

#endregion

#region USB 2.0 UTMI

/// <summary>USB 2.0 8-bit packet identifier bytes (4-bit PID + bitwise-inverted check nibble).</summary>
public enum UsbPid : byte
{
    /// <summary>OUT token.</summary>
    Out = 0xE1,
    /// <summary>IN token.</summary>
    In = 0x69,
    /// <summary>Start of Frame token.</summary>
    Sof = 0xA5,
    /// <summary>SETUP token.</summary>
    Setup = 0x2D,
    /// <summary>DATA0 packet.</summary>
    Data0 = 0xC3,
    /// <summary>DATA1 packet.</summary>
    Data1 = 0x4B,
    /// <summary>DATA2 packet.</summary>
    Data2 = 0x87,
    /// <summary>MDATA packet.</summary>
    MData = 0x0F,
    /// <summary>ACK handshake.</summary>
    Ack = 0xD2,
    /// <summary>NAK handshake.</summary>
    Nak = 0x5A,
    /// <summary>STALL handshake.</summary>
    Stall = 0x1E,
    /// <summary>NYET handshake.</summary>
    Nyet = 0x96,
    /// <summary>PRE/ERR special token.</summary>
    Pre = 0x3C
}

/// <summary>USB 2.0 CRC-5, CRC-16, NRZI/bit-stuffing, and UTMI wire packet helpers.</summary>
public static class UsbPacket
{
    /// <summary>Computes USB CRC-5 over an 11-bit token payload (addr + endpoint).</summary>
    public static byte ComputeCrc5(ushort token11)
    {
        uint crc = 0x1F;
        for (int i = 0; i < 11; i++)
        {
            bool bit = ((token11 >> i) & 1) != 0;
            bool inv = bit ^ ((crc & 0x10U) != 0);
            crc = (crc << 1) & 0x1FU;
            if (inv) crc ^= 0x05U;
        }
        uint rev = 0;
        for (int i = 0; i < 5; i++)
            if (((crc >> (4 - i)) & 1U) != 0) rev |= 1U << i;
        return (byte)(rev ^ 0x1FU);
    }

    /// <summary>Computes USB CRC-16 over packet payload bytes.</summary>
    public static ushort ComputeCrc16(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF;
        for (int idx = 0; idx < data.Length; idx++)
        {
            byte b = data[idx];
            for (int bit = 0; bit < 8; bit++)
            {
                bool dBit = ((b >> bit) & 1) != 0;
                bool xorFlag = dBit ^ ((crc & 0x8000U) != 0);
                crc = (crc << 1) & 0xFFFFU;
                if (xorFlag) crc ^= 0x8005U;
            }
        }
        uint rev = 0;
        for (int i = 0; i < 16; i++)
            if (((crc >> (15 - i)) & 1U) != 0) rev |= 1U << i;
        return (ushort)(rev ^ 0xFFFFU);
    }

    /// <summary>Encodes LSB-first packet bytes into 6-ones bit-stuffed NRZI levels (idle J=true).</summary>
    public static bool[] EncodeNrzi(ReadOnlySpan<byte> bytes)
    {
        var stuffed = new List<bool>(bytes.Length * 9);
        int ones = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            for (int b = 0; b < 8; b++)
            {
                bool bit = ((bytes[i] >> b) & 1) != 0;
                stuffed.Add(bit);
                if (bit) { ones++; if (ones == 6) { stuffed.Add(false); ones = 0; } }
                else ones = 0;
            }
        }
        bool[] nrzi = new bool[stuffed.Count];
        bool state = true;
        for (int i = 0; i < stuffed.Count; i++)
        {
            if (!stuffed[i]) state = !state; // NRZI transitions on 0
            nrzi[i] = state;
        }
        return nrzi;
    }

    /// <summary>Builds a 3-byte USB Token packet (<c>OUT</c>, <c>IN</c>, <c>SETUP</c>).</summary>
    public static byte[] BuildTokenPacket(UsbPid pid, byte address, byte endpoint)
    {
        ushort payload = (ushort)((address & 0x7F) | ((endpoint & 0xF) << 7));
        ushort word = (ushort)(payload | (ComputeCrc5(payload) << 11));
        return [(byte)pid, (byte)(word & 0xFF), (byte)(word >> 8)];
    }

    /// <summary>Builds a USB DATA packet with appended 16-bit CRC.</summary>
    public static byte[] BuildDataPacket(UsbPid dataPid, ReadOnlySpan<byte> payload)
    {
        ushort crc = ComputeCrc16(payload);
        byte[] pkt = new byte[1 + payload.Length + 2];
        pkt[0] = (byte)dataPid;
        payload.CopyTo(pkt.AsSpan(1));
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(1 + payload.Length, 2), crc);
        return pkt;
    }

    /// <summary>Builds a 1-byte USB handshake packet (<c>ACK</c>, <c>NAK</c>, <c>STALL</c>, <c>NYET</c>).</summary>
    public static byte[] BuildHandshakePacket(UsbPid pid) => [(byte)pid];
}

/// <summary>USB 2.0 UTMI 8-bit transceiver signal bundle.</summary>
public sealed class UtmiBus
{
    /// <summary>60 MHz UTMI reference clock.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>8-bit TX data input (<c>DataIn</c>/<c>tx_data</c>).</summary>
    public required IWideVectorPin TxData { get; init; }
    /// <summary>TX byte valid (<c>TXValid</c>).</summary>
    public required IBitPin TxValid { get; init; }
    /// <summary>TX ready handshake (<c>TXReady</c>).</summary>
    public required IBitPin TxReady { get; init; }
    /// <summary>8-bit RX data output (<c>DataOut</c>/<c>rx_data</c>).</summary>
    public required IWideVectorPin RxData { get; init; }
    /// <summary>RX byte valid (<c>RXValid</c>).</summary>
    public required IBitPin RxValid { get; init; }
    /// <summary>RX packet active (<c>RXActive</c>).</summary>
    public required IBitPin RxActive { get; init; }
    /// <summary>Optional RX error flag (<c>RXError</c>).</summary>
    public IBitPin? RxError { get; init; }

    /// <summary>Creates a crossed virtual Host/Device UTMI pair connecting Host TX to Device RX and vice versa.</summary>
    public static (UtmiBus Host, UtmiBus Device) CreateVirtualPair(VirtualProtocolClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var h2dData = new VirtualWidePin(8, clock);
        var h2dValid = new VirtualBitPin(clock);
        var h2dReady = new VirtualBitPin(clock) { Value = true };
        var d2hData = new VirtualWidePin(8, clock);
        var d2hValid = new VirtualBitPin(clock);
        var d2hReady = new VirtualBitPin(clock) { Value = true };
        var host = new UtmiBus
        {
            Clock = clock,
            TxData = h2dData, TxValid = h2dValid, TxReady = h2dReady,
            RxData = d2hData, RxValid = d2hValid, RxActive = d2hValid
        };
        var device = new UtmiBus
        {
            Clock = clock,
            TxData = d2hData, TxValid = d2hValid, TxReady = d2hReady,
            RxData = h2dData, RxValid = h2dValid, RxActive = h2dValid
        };
        return (host, device);
    }
}

/// <summary>USB 2.0 UTMI Host BFM implementing Control (SETUP/DATA/STATUS) and Bulk IN/OUT transfers.</summary>
public sealed class UsbUtmiHost
{
    readonly UtmiBus bus;
    readonly SemaphoreSlim mutex = new(1, 1);

    /// <summary>Creates a UTMI USB host controller bound to <paramref name="bus"/>.</summary>
    public UsbUtmiHost(UtmiBus bus)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        bus.TxValid.Write(false);
    }

    async Task SendPacketAsync(byte[] packet, CancellationToken ct)
    {
        for (int i = 0; i < packet.Length; i++)
        {
            bus.TxData.WriteUInt64(packet[i]);
            bus.TxValid.Write(true);
            while (true)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                if (bus.TxReady.Read()) break;
            }
        }
        bus.TxValid.Write(false);
        await bus.Clock.RisingEdgeAsync(ct);
    }

    async Task<byte[]> RecvPacketAsync(CancellationToken ct)
    {
        var pkt = new List<byte>();
        while (true)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (bus.RxValid.Read() || bus.RxActive.Read())
            {
                if (bus.RxValid.Read())
                    pkt.Add((byte)bus.RxData.ReadUInt64());
            }
            else if (pkt.Count > 0)
            {
                return [.. pkt];
            }
        }
    }

    /// <summary>Performs a USB Bulk OUT transaction and returns the device handshake PID (<c>ACK</c>/<c>NAK</c>/<c>STALL</c>).</summary>
    public async Task<UsbPid> BulkOutAsync(byte address, byte endpoint, ReadOnlyMemory<byte> payload, bool data1 = false, CancellationToken ct = default)
    {
        await mutex.WaitAsync(ct);
        try
        {
            await SendPacketAsync(UsbPacket.BuildTokenPacket(UsbPid.Out, address, endpoint), ct);
            await SendPacketAsync(UsbPacket.BuildDataPacket(data1 ? UsbPid.Data1 : UsbPid.Data0, payload.Span), ct);
            byte[] hs = await RecvPacketAsync(ct);
            return (UsbPid)hs[0];
        }
        finally { mutex.Release(); }
    }

    /// <summary>Performs a USB Bulk IN transaction, verifying CRC-16 and sending <c>ACK</c>, and returns the payload bytes.</summary>
    public async Task<byte[]> BulkInAsync(byte address, byte endpoint, CancellationToken ct = default)
    {
        await mutex.WaitAsync(ct);
        try
        {
            await SendPacketAsync(UsbPacket.BuildTokenPacket(UsbPid.In, address, endpoint), ct);
            byte[] pkt = await RecvPacketAsync(ct);
            if (pkt.Length == 1)
                throw new IOException($"USB Bulk IN handshake: {(UsbPid)pkt[0]}");
            if (pkt.Length < 3) throw new InvalidDataException("Truncated USB DATA packet.");
            byte[] payload = pkt.AsSpan(1, pkt.Length - 3).ToArray();
            ushort gotCrc = BinaryPrimitives.ReadUInt16LittleEndian(pkt.AsSpan(pkt.Length - 2, 2));
            if (gotCrc != UsbPacket.ComputeCrc16(payload))
                throw new InvalidDataException("USB CRC-16 mismatch.");
            await SendPacketAsync(UsbPacket.BuildHandshakePacket(UsbPid.Ack), ct);
            return payload;
        }
        finally { mutex.Release(); }
    }

    /// <summary>Executes a USB Control IN or OUT transfer (SETUP stage, optional DATA stage, STATUS stage).</summary>
    public async Task<byte[]> ControlTransferAsync(byte address, ReadOnlyMemory<byte> setup8Bytes, int inLength = 0, ReadOnlyMemory<byte> outData = default, CancellationToken ct = default)
    {
        if (setup8Bytes.Length != 8) throw new ArgumentOutOfRangeException(nameof(setup8Bytes), "SETUP packet requires 8 bytes.");
        await mutex.WaitAsync(ct);
        try
        {
            // SETUP stage
            await SendPacketAsync(UsbPacket.BuildTokenPacket(UsbPid.Setup, address, 0), ct);
            await SendPacketAsync(UsbPacket.BuildDataPacket(UsbPid.Data0, setup8Bytes.Span), ct);
            byte[] setupAck = await RecvPacketAsync(ct);
            if ((UsbPid)setupAck[0] != UsbPid.Ack)
                throw new IOException($"USB SETUP stage returned {(UsbPid)setupAck[0]}.");

            if (inLength > 0)
            {
                await SendPacketAsync(UsbPacket.BuildTokenPacket(UsbPid.In, address, 0), ct);
                byte[] dataPkt = await RecvPacketAsync(ct);
                var payload = dataPkt.AsSpan(1, dataPkt.Length - 3).ToArray();
                await SendPacketAsync(UsbPacket.BuildHandshakePacket(UsbPid.Ack), ct);
                // STATUS OUT (0-length DATA1)
                await SendPacketAsync(UsbPacket.BuildTokenPacket(UsbPid.Out, address, 0), ct);
                await SendPacketAsync(UsbPacket.BuildDataPacket(UsbPid.Data1, ReadOnlySpan<byte>.Empty), ct);
                _ = await RecvPacketAsync(ct);
                return payload;
            }
            if (!outData.IsEmpty)
            {
                await SendPacketAsync(UsbPacket.BuildTokenPacket(UsbPid.Out, address, 0), ct);
                await SendPacketAsync(UsbPacket.BuildDataPacket(UsbPid.Data1, outData.Span), ct);
                _ = await RecvPacketAsync(ct);
            }
            // STATUS IN (0-length DATA1)
            await SendPacketAsync(UsbPacket.BuildTokenPacket(UsbPid.In, address, 0), ct);
            _ = await RecvPacketAsync(ct);
            await SendPacketAsync(UsbPacket.BuildHandshakePacket(UsbPid.Ack), ct);
            return [];
        }
        finally { mutex.Release(); }
    }
}

/// <summary>USB 2.0 UTMI Device BFM servicing Control EP0 descriptor requests and Bulk IN/OUT endpoint queues.</summary>
public sealed class UsbUtmiDevice : IDisposable
{
    readonly UtmiBus bus;
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;
    readonly Dictionary<byte, Queue<byte[]>> bulkOutReceived = [];
    readonly Dictionary<byte, Queue<byte[]>> bulkInQueued = [];

    /// <summary>Creates and starts a UTMI USB device model.</summary>
    public UsbUtmiDevice(UtmiBus bus, byte[]? deviceDescriptor = null)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        DeviceDescriptor = deviceDescriptor ?? [18, 1, 0x00, 0x02, 0, 0, 0, 64, 0x34, 0x12, 0x78, 0x56, 0x00, 0x01, 1, 2, 3, 1];
        this.bus.TxValid.Write(false);
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>Device descriptor returned on EP0 GET_DESCRIPTOR Control requests.</summary>
    public byte[] DeviceDescriptor { get; }

    /// <summary>Enqueues an IN payload for endpoint <paramref name="endpoint"/>.</summary>
    public void QueueBulkIn(byte endpoint, ReadOnlySpan<byte> payload)
    {
        if (!bulkInQueued.TryGetValue(endpoint, out var q)) { q = new(); bulkInQueued[endpoint] = q; }
        q.Enqueue(payload.ToArray());
    }

    /// <summary>Attempts to dequeue received Bulk OUT payload for <paramref name="endpoint"/>.</summary>
    public bool TryDequeueBulkOut(byte endpoint, out byte[] payload)
    {
        if (bulkOutReceived.TryGetValue(endpoint, out var q) && q.Count > 0)
        {
            payload = q.Dequeue();
            return true;
        }
        payload = [];
        return false;
    }

    async Task SendPacketAsync(byte[] packet, CancellationToken ct)
    {
        for (int i = 0; i < packet.Length; i++)
        {
            bus.TxData.WriteUInt64(packet[i]);
            bus.TxValid.Write(true);
            while (true)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                if (bus.TxReady.Read()) break;
            }
        }
        bus.TxValid.Write(false);
        await bus.Clock.RisingEdgeAsync(ct);
    }

    async Task<byte[]> RecvPacketAsync(CancellationToken ct)
    {
        var pkt = new List<byte>();
        while (true)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (bus.RxValid.Read() || bus.RxActive.Read())
            {
                if (bus.RxValid.Read())
                    pkt.Add((byte)bus.RxData.ReadUInt64());
            }
            else if (pkt.Count > 0)
            {
                return [.. pkt];
            }
        }
    }

    async Task RunAsync(CancellationToken ct)
    {
        byte[]? controlResponse = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                byte[] token = await RecvPacketAsync(ct);
                if (token.Length < 3) continue;
                var pid = (UsbPid)token[0];
                ushort tokWord = BinaryPrimitives.ReadUInt16LittleEndian(token.AsSpan(1, 2));
                byte ep = (byte)((tokWord >> 7) & 0xF);

                if (pid == UsbPid.Setup)
                {
                    byte[] dataPkt = await RecvPacketAsync(ct);
                    if (dataPkt.Length >= 11)
                    {
                        byte bmReq = dataPkt[1];
                        byte bReq = dataPkt[2];
                        ushort wLen = BinaryPrimitives.ReadUInt16LittleEndian(dataPkt.AsSpan(7, 2));
                        if ((bmReq & 0x80) != 0 && bReq == 6) // GET_DESCRIPTOR
                        {
                            int n = Math.Min(wLen, DeviceDescriptor.Length);
                            controlResponse = DeviceDescriptor.AsSpan(0, n).ToArray();
                        }
                        else
                        {
                            controlResponse = null;
                        }
                    }
                    await SendPacketAsync(UsbPacket.BuildHandshakePacket(UsbPid.Ack), ct);
                }
                else if (pid == UsbPid.Out)
                {
                    byte[] dataPkt = await RecvPacketAsync(ct);
                    if (dataPkt.Length >= 3)
                    {
                        var payload = dataPkt.AsSpan(1, dataPkt.Length - 3);
                        ushort gotCrc = BinaryPrimitives.ReadUInt16LittleEndian(dataPkt.AsSpan(dataPkt.Length - 2, 2));
                        if (gotCrc != UsbPacket.ComputeCrc16(payload))
                            await SendPacketAsync(UsbPacket.BuildHandshakePacket(UsbPid.Stall), ct);
                        else
                        {
                            if (ep > 0 || payload.Length > 0)
                            {
                                if (!bulkOutReceived.TryGetValue(ep, out var q)) { q = new(); bulkOutReceived[ep] = q; }
                                q.Enqueue(payload.ToArray());
                            }
                            await SendPacketAsync(UsbPacket.BuildHandshakePacket(UsbPid.Ack), ct);
                        }
                    }
                }
                else if (pid == UsbPid.In)
                {
                    if (ep == 0)
                    {
                        byte[] resp = controlResponse ?? [];
                        controlResponse = null;
                        await SendPacketAsync(UsbPacket.BuildDataPacket(UsbPid.Data1, resp), ct);
                        _ = await RecvPacketAsync(ct); // ACK
                    }
                    else if (bulkInQueued.TryGetValue(ep, out var q) && q.Count > 0)
                    {
                        byte[] resp = q.Dequeue();
                        await SendPacketAsync(UsbPacket.BuildDataPacket(UsbPid.Data0, resp), ct);
                        _ = await RecvPacketAsync(ct); // ACK
                    }
                    else
                    {
                        await SendPacketAsync(UsbPacket.BuildHandshakePacket(UsbPid.Nak), ct);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

#endregion

#region SRAM / SDRAM / DDR / HyperBus Memory Models

/// <summary>Asynchronous/synchronous static RAM signal bundle.</summary>
public sealed class SramBus
{
    /// <summary>Simulation sampling clock.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Active-low chip enable (<c>CE_N</c>).</summary>
    public required IBitPin CsN { get; init; }
    /// <summary>Active-low output enable (<c>OE_N</c>).</summary>
    public required IBitPin OeN { get; init; }
    /// <summary>Active-low write enable (<c>WE_N</c>).</summary>
    public required IBitPin WeN { get; init; }
    /// <summary>Word/byte address bus.</summary>
    public required IWideVectorPin Addr { get; init; }
    /// <summary>Incoming DQ data from controller.</summary>
    public required IWideVectorPin DqIn { get; init; }
    /// <summary>Outgoing DQ data from SRAM.</summary>
    public required IWideVectorPin DqOut { get; init; }
    /// <summary>Optional DQ output-enable drove high during reads.</summary>
    public IBitPin? DqOe { get; init; }
    /// <summary>Optional active-low byte lane mask (<c>LB_N/UB_N/BE_N</c>).</summary>
    public IWideVectorPin? ByteMaskN { get; init; }
}

/// <summary>Behavioral SRAM chip model backed by a <see cref="MemoryRegion"/> with byte-enable support.</summary>
public sealed class SramModel : IDisposable
{
    readonly SramBus bus;
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;

    /// <summary>Creates and starts an SRAM model backed by <paramref name="sizeBytes"/>.</summary>
    public SramModel(SramBus bus, int sizeBytes = 64 * 1024, bool wordAddressed = true)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        Memory = new MemoryRegion(sizeBytes);
        WordAddressed = wordAddressed;
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>Backing RAM storage.</summary>
    public MemoryRegion Memory { get; }
    /// <summary>True when <c>Addr</c> indexes data-width words rather than raw bytes.</summary>
    public bool WordAddressed { get; }

    async Task RunAsync(CancellationToken ct)
    {
        int wBytes = Math.Max(1, bus.DqIn.Width / 8);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                bool ceN = bus.CsN.Read();
                bool weN = bus.WeN.Read();
                bool oeN = bus.OeN.Read();
                if (ceN) { bus.DqOe?.Write(false); continue; }

                ulong a = bus.Addr.ReadUInt64();
                ulong byteAddr = WordAddressed ? a * (ulong)wBytes : a;
                ulong beN = bus.ByteMaskN?.ReadUInt64() ?? 0UL;

                if (!weN)
                {
                    bus.DqOe?.Write(false);
                    byte[] din = new byte[wBytes];
                    bus.DqIn.ReadBytes(din);
                    for (int lane = 0; lane < wBytes; lane++)
                    {
                        if (((beN >> lane) & 1UL) != 0) continue; // active-low byte mask
                        Memory.Buffer[(int)((byteAddr + (ulong)lane) % (ulong)Memory.Size)] = din[lane];
                    }
                }
                else if (!oeN)
                {
                    byte[] dout = new byte[wBytes];
                    for (int lane = 0; lane < wBytes; lane++)
                        dout[lane] = Memory.Buffer[(int)((byteAddr + (ulong)lane) % (ulong)Memory.Size)];
                    bus.DqOut.WriteBytes(dout);
                    bus.DqOe?.Write(true);
                }
                else
                {
                    bus.DqOe?.Write(false);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

/// <summary>JEDEC SDR SDRAM command pins bundle.</summary>
public sealed class SdramBus
{
    /// <summary>SDRAM clock (<c>CK</c>).</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Chip select active low (<c>CS_N</c>).</summary>
    public required IBitPin CsN { get; init; }
    /// <summary>Row address strobe active low (<c>RAS_N</c>).</summary>
    public required IBitPin RasN { get; init; }
    /// <summary>Column address strobe active low (<c>CAS_N</c>).</summary>
    public required IBitPin CasN { get; init; }
    /// <summary>Write enable active low (<c>WE_N</c>).</summary>
    public required IBitPin WeN { get; init; }
    /// <summary>Bank address (<c>BA</c>).</summary>
    public required IWideVectorPin Ba { get; init; }
    /// <summary>Row/column multiplexed address (<c>A</c>).</summary>
    public required IWideVectorPin Addr { get; init; }
    /// <summary>Write data input (<c>DQ_IN</c>).</summary>
    public required IWideVectorPin DqIn { get; init; }
    /// <summary>Read data output (<c>DQ_OUT</c>).</summary>
    public required IWideVectorPin DqOut { get; init; }
    /// <summary>Optional DQ output valid/enable during reads.</summary>
    public IBitPin? DqOe { get; init; }
    /// <summary>Optional data byte mask (<c>DQM</c>).</summary>
    public IWideVectorPin? Dqm { get; init; }

    /// <summary>Creates a virtual <see cref="SdramBus"/>.</summary>
    public static SdramBus CreateVirtual(VirtualProtocolClock clock, int dataBits = 16, int addrBits = 13, int bankBits = 2) => new()
    {
        Clock = clock ?? throw new ArgumentNullException(nameof(clock)),
        CsN = new VirtualBitPin(clock),
        RasN = new VirtualBitPin(clock) { Value = true },
        CasN = new VirtualBitPin(clock) { Value = true },
        WeN = new VirtualBitPin(clock) { Value = true },
        Ba = new VirtualWidePin(bankBits, clock),
        Addr = new VirtualWidePin(addrBits, clock),
        DqIn = new VirtualWidePin(dataBits, clock),
        DqOut = new VirtualWidePin(dataBits, clock),
        DqOe = new VirtualBitPin(clock),
        Dqm = new VirtualWidePin(Math.Max(1, dataBits / 8), clock)
    };

    /// <summary>Drives a JEDEC command tuple onto <c>CS_N/RAS_N/CAS_N/WE_N/BA/A</c>.</summary>
    public void DriveCommand(bool csN, bool rasN, bool casN, bool weN, ulong bank = 0, ulong addr = 0)
    {
        CsN.Write(csN);
        RasN.Write(rasN);
        CasN.Write(casN);
        WeN.Write(weN);
        Ba.WriteUInt64(bank);
        Addr.WriteUInt64(addr);
    }
}

/// <summary>SDRAM timing constraint parameters in clock cycles.</summary>
public sealed class SdramTiming
{
    /// <summary>ACTIVE to READ/WRITE delay (<c>tRCD</c>, default 2).</summary>
    public int TrCd { get; init; } = 2;
    /// <summary>PRECHARGE to ACTIVE delay (<c>tRP</c>, default 2).</summary>
    public int Trp { get; init; } = 2;
    /// <summary>ACTIVE to PRECHARGE minimum row open cycles (<c>tRAS</c>, default 4).</summary>
    public int Tras { get; init; } = 4;
    /// <summary>Default CAS latency (<c>CL</c>, default 2).</summary>
    public int DefaultCasLatency { get; init; } = 2;
}

/// <summary>Behavioral 4-bank JEDEC SDR SDRAM model tracking row activation, <c>LMR</c>, burst reads/writes, precharge, and timing violations.</summary>
public sealed class SdramModel : IDisposable
{
    readonly SdramBus bus;
    readonly SdramTiming timing;
    readonly SparseMemory mem = new();
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;

    /// <summary>Creates and starts a JEDEC SDR SDRAM model.</summary>
    public SdramModel(SdramBus bus, SdramTiming? timing = null, int bankCount = 4, int columnBits = 9)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        this.timing = timing ?? new SdramTiming();
        BankCount = bankCount;
        ColumnBits = columnBits;
        CasLatency = this.timing.DefaultCasLatency;
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>Number of SDRAM banks.</summary>
    public int BankCount { get; }
    /// <summary>Column address bit count per row.</summary>
    public int ColumnBits { get; }
    /// <summary>Configured CAS latency from Mode Register (or default).</summary>
    public int CasLatency { get; private set; }
    /// <summary>Configured burst length (1, 2, 4, or 8).</summary>
    public int BurstLength { get; private set; } = 1;
    /// <summary>Total timing or protocol violations recorded.</summary>
    public int TimingViolationCount { get; private set; }
    /// <summary>Most recent violation description, or null if clean.</summary>
    public string? LastViolation { get; private set; }
    /// <summary>Backing sparse byte storage.</summary>
    public SparseMemory Memory => mem;

    ulong FlatAddress(int bank, int row, int col, int wBytes)
        => ((((ulong)bank << 13) | (ulong)(uint)row) << ColumnBits | (ulong)(uint)col) * (ulong)wBytes;

    void RecordViolation(string msg) { TimingViolationCount++; LastViolation = msg; }

    async Task RunAsync(CancellationToken ct)
    {
        int wBytes = Math.Max(1, bus.DqIn.Width / 8);
        int[] openRow = new int[BankCount];
        Array.Fill(openRow, -1);
        ulong[] actCycle = new ulong[BankCount];
        ulong[] preCycle = new ulong[BankCount];
        var readQueue = new Queue<(ulong DueCycle, byte[] Data)>();
        var writeBurst = new Queue<ulong>();
        ulong cycle = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                cycle++;

                // Output due read data
                if (readQueue.Count > 0 && readQueue.Peek().DueCycle <= cycle)
                {
                    var (_, rd) = readQueue.Dequeue();
                    bus.DqOut.WriteBytes(rd);
                    bus.DqOe?.Write(true);
                }
                else
                {
                    bus.DqOe?.Write(false);
                }

                // Consume active write burst beat
                if (writeBurst.Count > 0)
                {
                    ulong dst = writeBurst.Dequeue();
                    byte[] wr = new byte[wBytes];
                    bus.DqIn.ReadBytes(wr);
                    ulong dqm = bus.Dqm?.ReadUInt64() ?? 0UL;
                    for (int l = 0; l < wBytes; l++)
                        if (((dqm >> l) & 1UL) == 0)
                            mem.Write(dst + (ulong)l, wr.AsSpan(l, 1));
                }

                if (bus.CsN.Read()) continue;
                bool ras = bus.RasN.Read();
                bool cas = bus.CasN.Read();
                bool we = bus.WeN.Read();
                int bank = (int)(bus.Ba.ReadUInt64() % (ulong)BankCount);
                ulong a = bus.Addr.ReadUInt64();

                if (ras && cas && we) continue; // NOP
                if (!ras && cas && we) // ACTIVE
                {
                    if (openRow[bank] >= 0) RecordViolation($"ACTIVE to already-open bank {bank}");
                    if (preCycle[bank] > 0 && cycle - preCycle[bank] < (ulong)timing.Trp)
                        RecordViolation($"tRP violated on bank {bank}");
                    openRow[bank] = (int)a;
                    actCycle[bank] = cycle;
                }
                else if (!ras && cas && !we) // PRECHARGE
                {
                    bool all = (a & (1UL << 10)) != 0;
                    for (int b = 0; b < BankCount; b++)
                    {
                        if (!all && b != bank) continue;
                        if (openRow[b] >= 0 && cycle - actCycle[b] < (ulong)timing.Tras)
                            RecordViolation($"tRAS violated on bank {b}");
                        openRow[b] = -1;
                        preCycle[b] = cycle;
                    }
                }
                else if (ras && !cas && we) // READ
                {
                    if (openRow[bank] < 0) RecordViolation($"READ on closed bank {bank}");
                    else if (cycle - actCycle[bank] < (ulong)timing.TrCd) RecordViolation($"tRCD violated on READ bank {bank}");
                    int col = (int)(a & ((1UL << ColumnBits) - 1UL));
                    for (int beat = 0; beat < BurstLength; beat++)
                    {
                        byte[] rd = new byte[wBytes];
                        mem.Read(FlatAddress(bank, openRow[bank], col + beat, wBytes), rd);
                        readQueue.Enqueue((cycle + (ulong)Math.Max(1, CasLatency) + (ulong)beat, rd));
                    }
                }
                else if (ras && !cas && !we) // WRITE
                {
                    if (openRow[bank] < 0) RecordViolation($"WRITE on closed bank {bank}");
                    else if (cycle - actCycle[bank] < (ulong)timing.TrCd) RecordViolation($"tRCD violated on WRITE bank {bank}");
                    int col = (int)(a & ((1UL << ColumnBits) - 1UL));
                    byte[] wr = new byte[wBytes];
                    bus.DqIn.ReadBytes(wr);
                    ulong dqm = bus.Dqm?.ReadUInt64() ?? 0UL;
                    ulong dst0 = FlatAddress(bank, openRow[bank], col, wBytes);
                    for (int l = 0; l < wBytes; l++)
                        if (((dqm >> l) & 1UL) == 0)
                            mem.Write(dst0 + (ulong)l, wr.AsSpan(l, 1));
                    for (int beat = 1; beat < BurstLength; beat++)
                        writeBurst.Enqueue(FlatAddress(bank, openRow[bank], col + beat, wBytes));
                }
                else if (!ras && !cas && !we) // LMR
                {
                    int blCode = (int)(a & 0x7);
                    BurstLength = blCode switch { 0 => 1, 1 => 2, 2 => 4, 3 => 8, _ => 1 };
                    int cl = (int)((a >> 4) & 0x7);
                    if (cl >= 1) CasLatency = cl;
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

/// <summary>DDR3/DDR4 behavioral memory timing constraints in clock cycles.</summary>
public sealed class DdrTiming
{
    /// <summary>ACTIVE to READ/WRITE delay (<c>tRCD</c>).</summary>
    public int TrCd { get; init; } = 3;
    /// <summary>PRECHARGE to ACTIVE delay (<c>tRP</c>).</summary>
    public int Trp { get; init; } = 3;
    /// <summary>ACTIVE to PRECHARGE delay (<c>tRAS</c>).</summary>
    public int Tras { get; init; } = 6;
    /// <summary>CAS Read Latency (<c>CL</c>).</summary>
    public int Cl { get; init; } = 4;
    /// <summary>CAS Write Latency (<c>CWL</c>).</summary>
    public int Cwl { get; init; } = 3;
    /// <summary>Fixed burst length (default BL8).</summary>
    public int BurstLength { get; init; } = 8;
}

/// <summary>8-bank JEDEC DDR3/DDR4 behavioral memory model supporting BL8 bursts and <c>tRCD</c>/<c>tRP</c>/<c>tRAS</c> violation tracking.</summary>
public sealed class DdrMemoryModel : IDisposable
{
    readonly SdramModel inner;

    /// <summary>Creates a DDR3/DDR4 memory model reusing an <see cref="SdramBus"/> interface (8 banks, BL8 default).</summary>
    public DdrMemoryModel(SdramBus bus, DdrTiming? timing = null, int columnBits = 10)
    {
        var t = timing ?? new DdrTiming();
        Timing = t;
        inner = new SdramModel(bus, new SdramTiming { TrCd = t.TrCd, Trp = t.Trp, Tras = t.Tras, DefaultCasLatency = t.Cl }, bankCount: 8, columnBits: columnBits);
        BurstLength = t.BurstLength;
    }

    /// <summary>Configured DDR timing constraints.</summary>
    public DdrTiming Timing { get; }
    /// <summary>Configured burst length (default 8).</summary>
    public int BurstLength { get; }
    /// <summary>Sparse backing byte memory.</summary>
    public SparseMemory Memory => inner.Memory;
    /// <summary>Total <c>tRCD</c>/<c>tRP</c>/<c>tRAS</c> or closed-bank violations detected.</summary>
    public int TimingViolationCount => inner.TimingViolationCount;
    /// <summary>Description of most recent timing violation.</summary>
    public string? LastViolation => inner.LastViolation;

    /// <inheritdoc />
    public void Dispose() => inner.Dispose();
}

/// <summary>HyperBus (HyperRAM/HyperFlash) pin bundle with 8-bit bidirectional DQ, RWDS, CS_N, and CK.</summary>
public sealed class HyperBusPins
{
    /// <summary>Simulation pacing clock.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>HyperBus clock (<c>CK</c>).</summary>
    public required IBitPin Ck { get; init; }
    /// <summary>Chip select active low (<c>CS_N</c>).</summary>
    public required IBitPin CsN { get; init; }
    /// <summary>8-bit outgoing DQ pins.</summary>
    public required IWideVectorPin DqOut { get; init; }
    /// <summary>8-bit incoming observed DQ bus.</summary>
    public required IWideVectorPin DqIn { get; init; }
    /// <summary>DQ output enable.</summary>
    public required IBitPin DqOe { get; init; }
    /// <summary>Read/Write Data Strobe (<c>RWDS</c>) outgoing.</summary>
    public required IBitPin RwdsOut { get; init; }
    /// <summary>Observed <c>RWDS</c> bus level.</summary>
    public required IBitPin RwdsIn { get; init; }
    /// <summary>Optional <c>RWDS</c> output enable.</summary>
    public IBitPin? RwdsOe { get; init; }

    /// <summary>Creates a matched pair of virtual master/slave <see cref="HyperBusPins"/> over 8-bit and 1-bit <see cref="VirtualTriStateNet"/>s.</summary>
    public static (HyperBusPins Master, HyperBusPins Slave) CreateVirtualPair(VirtualProtocolClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var dqNet = new VirtualTriStateNet(8, clock);
        var rwdsNet = new VirtualTriStateNet(1, clock);
        var mDq = dqNet.CreateDriver(false);
        var sDq = dqNet.CreateDriver(false);
        var mRwds = rwdsNet.CreateDriver(false);
        var sRwds = rwdsNet.CreateDriver(false);
        var ck = new VirtualBitPin(clock);
        var csn = new VirtualBitPin(clock) { Value = true };

        var master = new HyperBusPins
        {
            Clock = clock, Ck = ck, CsN = csn,
            DqOut = mDq, DqIn = dqNet, DqOe = new VirtualTriStateOePin(mDq),
            RwdsOut = mRwds, RwdsIn = rwdsNet, RwdsOe = new VirtualTriStateOePin(mRwds)
        };
        var slave = new HyperBusPins
        {
            Clock = clock, Ck = ck, CsN = csn,
            DqOut = sDq, DqIn = dqNet, DqOe = new VirtualTriStateOePin(sDq),
            RwdsOut = sRwds, RwdsIn = rwdsNet, RwdsOe = new VirtualTriStateOePin(sRwds)
        };
        return (master, slave);
    }

    sealed class VirtualTriStateOePin(VirtualTriStateDriver d) : IBitPin
    {
        public bool Read() => d.DriveEnabled;
        public void Write(bool value) => d.DriveEnabled = value;
    }
}

/// <summary>HyperBus master BFM driving 48-bit Command-Address (CA) headers and DDR byte bursts on CK rising/falling edges.</summary>
public sealed class HyperBusMaster
{
    readonly HyperBusPins bus;

    /// <summary>Creates a HyperBus master bound to <paramref name="bus"/>.</summary>
    public HyperBusMaster(HyperBusPins bus)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        bus.CsN.Write(true);
        bus.Ck.Write(false);
        bus.DqOe.Write(false);
        bus.RwdsOe?.Write(false);
    }

    /// <summary>Executes a HyperBus read returning <paramref name="halfWords"/> 16-bit half-words starting at half-word address <paramref name="halfWordAddress"/>.</summary>
    public async Task<ushort[]> ReadHalfWordsAsync(ulong halfWordAddress, int halfWords, bool registerSpace = false, bool linearBurst = true, int latencyCycles = 3, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(halfWords);
        ulong ca = BuildCa(isRead: true, registerSpace, linearBurst, halfWordAddress);
        ushort[] result = new ushort[halfWords];

        bus.Ck.Write(false);
        bus.CsN.Write(false);
        bus.DqOe.Write(true);
        bus.RwdsOe?.Write(false);
        await bus.Clock.RisingEdgeAsync(ct);

        // Shift 6 CA bytes over 3 DDR clock cycles (rising/falling edges)
        for (int i = 5; i >= 0; i--)
        {
            bus.DqOut.WriteUInt64((ca >> (i * 8)) & 0xFF);
            bus.Ck.Write((i & 1) != 0);
            await bus.Clock.RisingEdgeAsync(ct);
        }

        bus.DqOe.Write(false);
        for (int c = 0; c < latencyCycles * 2; c++)
        {
            bus.Ck.Write((c & 1) == 0);
            await bus.Clock.RisingEdgeAsync(ct);
        }

        for (int w = 0; w < halfWords; w++)
        {
            bus.Ck.Write(true);
            await bus.Clock.RisingEdgeAsync(ct);
            byte hi = (byte)bus.DqIn.ReadUInt64();
            bus.Ck.Write(false);
            await bus.Clock.RisingEdgeAsync(ct);
            byte lo = (byte)bus.DqIn.ReadUInt64();
            result[w] = (ushort)((hi << 8) | lo);
        }

        bus.CsN.Write(true);
        await bus.Clock.RisingEdgeAsync(ct);
        return result;
    }

    /// <summary>Executes a HyperBus write of 16-bit half-words to memory or register space.</summary>
    public async Task WriteHalfWordsAsync(ulong halfWordAddress, ReadOnlyMemory<ushort> halfWords, bool registerSpace = false, bool linearBurst = true, int latencyCycles = 3, CancellationToken ct = default)
    {
        if (halfWords.IsEmpty) return;
        ulong ca = BuildCa(isRead: false, registerSpace, linearBurst, halfWordAddress);

        bus.Ck.Write(false);
        bus.CsN.Write(false);
        bus.DqOe.Write(true);
        bus.RwdsOe?.Write(false);
        await bus.Clock.RisingEdgeAsync(ct);

        for (int i = 5; i >= 0; i--)
        {
            bus.DqOut.WriteUInt64((ca >> (i * 8)) & 0xFF);
            bus.Ck.Write((i & 1) != 0);
            await bus.Clock.RisingEdgeAsync(ct);
        }

        if (!registerSpace)
        {
            for (int c = 0; c < latencyCycles * 2; c++)
            {
                bus.Ck.Write((c & 1) == 0);
                await bus.Clock.RisingEdgeAsync(ct);
            }
        }

        bus.RwdsOe?.Write(true);
        bus.RwdsOut.Write(false); // unmasked (RWDS=0 means write enabled)
        for (int w = 0; w < halfWords.Length; w++)
        {
            ushort val = halfWords.Span[w];
            bus.DqOut.WriteUInt64((ulong)(val >> 8));
            bus.Ck.Write(true);
            await bus.Clock.RisingEdgeAsync(ct);
            bus.DqOut.WriteUInt64((ulong)(val & 0xFF));
            bus.Ck.Write(false);
            await bus.Clock.RisingEdgeAsync(ct);
        }

        bus.DqOe.Write(false);
        bus.RwdsOe?.Write(false);
        bus.CsN.Write(true);
        await bus.Clock.RisingEdgeAsync(ct);
    }

    internal static ulong BuildCa(bool isRead, bool registerSpace, bool linearBurst, ulong halfWordAddress)
    {
        ulong ca = 0;
        if (isRead) ca |= 1UL << 47;
        if (registerSpace) ca |= 1UL << 46;
        if (linearBurst) ca |= 1UL << 45;
        ca |= ((halfWordAddress >> 3) & 0x1FFF_FFFFUL) << 16;
        ca |= halfWordAddress & 0x7UL;
        return ca;
    }
}

/// <summary>Behavioral HyperBus HyperRAM/HyperFlash slave model supporting memory and register space DDR transactions.</summary>
public sealed class HyperBusSlave : IDisposable
{
    readonly HyperBusPins bus;
    readonly Dictionary<ulong, ushort> registers = new() { [0] = 0x0C81, [1] = 0x8F1F };
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;

    /// <summary>Creates and starts a HyperBus slave backed by <paramref name="sizeBytes"/> RAM.</summary>
    public HyperBusSlave(HyperBusPins bus, int sizeBytes = 64 * 1024, int latencyCycles = 3)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        Memory = new MemoryRegion(sizeBytes);
        LatencyCycles = latencyCycles;
        this.bus.DqOe.Write(false);
        this.bus.RwdsOe?.Write(false);
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>Backing byte memory (big-endian half-words on wire).</summary>
    public MemoryRegion Memory { get; }
    /// <summary>Initial latency cycles expected after CA phase.</summary>
    public int LatencyCycles { get; set; }
    /// <summary>Direct access to HyperBus identification/configuration registers.</summary>
    public IDictionary<ulong, ushort> Registers => registers;

    async Task RunAsync(CancellationToken ct)
    {
        try
        {
            bool prevCsN = bus.CsN.Read();
            bool prevCk = bus.Ck.Read();
            int caBytes = 0;
            ulong ca = 0;
            int latHalfCycles = 0;
            bool isRead = false;
            bool regSpace = false;
            ulong hwAddr = 0;
            int dataPhaseByte = 0;
            byte pendingHi = 0;

            while (!ct.IsCancellationRequested)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                bool csN = bus.CsN.Read();
                bool ck = bus.Ck.Read();

                if (prevCsN && !csN)
                {
                    caBytes = 0;
                    ca = 0;
                    latHalfCycles = LatencyCycles * 2;
                    dataPhaseByte = 0;
                    bus.DqOe.Write(false);
                    bus.RwdsOe?.Write(false);
                }
                else if (!prevCsN && csN)
                {
                    bus.DqOe.Write(false);
                    bus.RwdsOe?.Write(false);
                }
                else if (!csN && ck != prevCk)
                {
                    if (caBytes < 6)
                    {
                        byte b = (byte)bus.DqIn.ReadUInt64();
                        ca = (ca << 8) | b;
                        caBytes++;
                        if (caBytes == 6)
                        {
                            isRead = ((ca >> 47) & 1UL) != 0;
                            regSpace = ((ca >> 46) & 1UL) != 0;
                            hwAddr = (((ca >> 16) & 0x1FFF_FFFFUL) << 3) | (ca & 0x7UL);
                            if (!isRead && regSpace) latHalfCycles = 0;
                        }
                    }
                    else if (latHalfCycles > 0)
                    {
                        latHalfCycles--;
                        if (latHalfCycles == 0 && isRead)
                        {
                            ushort val = regSpace
                                ? (registers.TryGetValue(hwAddr, out var rv) ? rv : (ushort)0)
                                : BinaryPrimitives.ReadUInt16BigEndian(Memory.Buffer.AsSpan((int)((hwAddr * 2UL) % (ulong)(Memory.Size - 1)), 2));
                            bus.DqOut.WriteUInt64((ulong)(val >> 8));
                            bus.DqOe.Write(true);
                            bus.RwdsOe?.Write(true);
                            bus.RwdsOut.Write(true);
                        }
                    }
                    else
                    {
                        if (isRead)
                        {
                            dataPhaseByte++;
                            if ((dataPhaseByte & 1) == 1)
                            {
                                ushort val = regSpace
                                    ? (registers.TryGetValue(hwAddr, out var rv) ? rv : (ushort)0)
                                    : BinaryPrimitives.ReadUInt16BigEndian(Memory.Buffer.AsSpan((int)((hwAddr * 2UL) % (ulong)(Memory.Size - 1)), 2));
                                bus.DqOut.WriteUInt64((ulong)(val & 0xFF));
                                hwAddr++;
                            }
                            else
                            {
                                ushort val = regSpace
                                    ? (registers.TryGetValue(hwAddr, out var rv) ? rv : (ushort)0)
                                    : BinaryPrimitives.ReadUInt16BigEndian(Memory.Buffer.AsSpan((int)((hwAddr * 2UL) % (ulong)(Memory.Size - 1)), 2));
                                bus.DqOut.WriteUInt64((ulong)(val >> 8));
                            }
                        }
                        else
                        {
                            byte b = (byte)bus.DqIn.ReadUInt64();
                            if ((dataPhaseByte & 1) == 0)
                            {
                                pendingHi = b;
                            }
                            else if (!bus.RwdsIn.Read())
                            {
                                ushort val = (ushort)((pendingHi << 8) | b);
                                if (regSpace) registers[hwAddr] = val;
                                else BinaryPrimitives.WriteUInt16BigEndian(Memory.Buffer.AsSpan((int)((hwAddr * 2UL) % (ulong)(Memory.Size - 1)), 2), val);
                                hwAddr++;
                            }
                            dataPhaseByte++;
                        }
                    }
                }

                prevCsN = csN;
                prevCk = ck;
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

#endregion
