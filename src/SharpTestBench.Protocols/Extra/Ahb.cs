namespace SharpTestBench.Protocols;

/// <summary>AMBA AHB/AHB-Lite <c>HTRANS</c> transfer types.</summary>
public enum AhbTransferType : byte
{
    /// <summary>No data transfer required.</summary>
    Idle = 0,
    /// <summary>Master busy inside ongoing burst.</summary>
    Busy = 1,
    /// <summary>Single transfer or first beat of a burst.</summary>
    NonSeq = 2,
    /// <summary>Subsequent beat of an active burst.</summary>
    Seq = 3
}

/// <summary>AMBA AHB/AHB-Lite <c>HBURST</c> burst types.</summary>
public enum AhbBurstType : byte
{
    /// <summary>Single transfer.</summary>
    Single = 0,
    /// <summary>Incrementing burst of unspecified length.</summary>
    Incr = 1,
    /// <summary>4-beat wrapping burst.</summary>
    Wrap4 = 2,
    /// <summary>4-beat incrementing burst.</summary>
    Incr4 = 3,
    /// <summary>8-beat wrapping burst.</summary>
    Wrap8 = 4,
    /// <summary>8-beat incrementing burst.</summary>
    Incr8 = 5,
    /// <summary>16-beat wrapping burst.</summary>
    Wrap16 = 6,
    /// <summary>16-beat incrementing burst.</summary>
    Incr16 = 7
}

/// <summary>AMBA AHB / AHB-Lite arbitrary-width signal bundle supporting pipelined address/data phases, bursts, wait states, and two-cycle errors.</summary>
public sealed class AhbBus
{
    /// <summary>Reference AHB clock (<c>HCLK</c>).</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Optional reset pin.</summary>
    public IBitPin? Reset { get; init; }
    /// <summary>True when <see cref="Reset"/> is active-high.</summary>
    public bool ResetActiveHigh { get; init; }

    /// <summary>Byte address (<c>HADDR</c>).</summary>
    public required IWideVectorPin HAddr { get; init; }
    /// <summary>Write data (<c>HWDATA</c>).</summary>
    public required IWideVectorPin HWData { get; init; }
    /// <summary>Read data (<c>HRDATA</c>).</summary>
    public required IWideVectorPin HRData { get; init; }
    /// <summary>Write direction (<c>HWRITE</c>).</summary>
    public required IBitPin HWrite { get; init; }
    /// <summary>Log2 transfer width in bytes (<c>HSIZE</c>).</summary>
    public required IWideVectorPin HSize { get; init; }
    /// <summary>Burst type (<c>HBURST</c>).</summary>
    public required IWideVectorPin HBurst { get; init; }
    /// <summary>Transfer type (<c>HTRANS</c>).</summary>
    public required IWideVectorPin HTrans { get; init; }
    /// <summary>Optional slave select (<c>HSEL</c>).</summary>
    public IBitPin? HSel { get; init; }
    /// <summary>Optional protection bits (<c>HPROT</c>).</summary>
    public IWideVectorPin? HProt { get; init; }
    /// <summary>Optional master lock (<c>HMASTLOCK</c>).</summary>
    public IBitPin? HMasterLock { get; init; }
    /// <summary>Transfer ready (<c>HREADYOUT</c>/<c>HREADY</c>).</summary>
    public required IBitPin HReady { get; init; }
    /// <summary>Optional separate bus ready input (<c>HREADYIN</c>).</summary>
    public IBitPin? HReadyIn { get; init; }
    /// <summary>Transfer error response (<c>HRESP</c>: 0=OKAY, 1=ERROR).</summary>
    public required IBitPin HResp { get; init; }

    /// <summary>Width of AHB data bus in bytes.</summary>
    public int DataWidthBytes => Math.Max(1, HWData.Width / 8);

    /// <summary>True when <see cref="Reset"/> is asserted.</summary>
    public bool IsInReset => Reset is not null && Reset.Read() == ResetActiveHigh;

    /// <summary>Auto-wires an <see cref="AhbBus"/> using <paramref name="resolver"/> and <paramref name="prefix"/>.</summary>
    public static AhbBus FromPrefix(IPinResolver resolver, IProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(clock);
        IBitPin? rst = reset ?? resolver.OptionalBit(prefix, "hresetn", "reset_n", "rst_n", "reset", "rst");
        return new AhbBus
        {
            Clock = clock,
            Reset = rst,
            ResetActiveHigh = resetActiveHigh,
            HAddr = resolver.RequireWide(prefix, "haddr"),
            HWData = resolver.RequireWide(prefix, "hwdata"),
            HRData = resolver.RequireWide(prefix, "hrdata"),
            HWrite = resolver.RequireBit(prefix, "hwrite"),
            HSize = resolver.RequireWide(prefix, "hsize"),
            HBurst = resolver.RequireWide(prefix, "hburst"),
            HTrans = resolver.RequireWide(prefix, "htrans"),
            HSel = resolver.OptionalBit(prefix, "hsel"),
            HProt = resolver.OptionalWide(prefix, "hprot"),
            HMasterLock = resolver.OptionalBit(prefix, "hmastlock"),
            HReady = resolver.RequireBit(prefix, "hreadyout", "hready"),
            HReadyIn = resolver.OptionalBit(prefix, "hreadyin", "hready"),
            HResp = resolver.RequireBit(prefix, "hresp")
        };
    }

    /// <summary>Creates a virtual in-memory <see cref="AhbBus"/> for simulation and unit testing.</summary>
    public static AhbBus CreateVirtual(VirtualProtocolClock clock, int dataBits = 32, int addrBits = 32)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var hready = new VirtualBitPin(clock) { Value = true };
        return new AhbBus
        {
            Clock = clock,
            HAddr = new VirtualWidePin(addrBits, clock),
            HWData = new VirtualWidePin(dataBits, clock),
            HRData = new VirtualWidePin(dataBits, clock),
            HWrite = new VirtualBitPin(clock),
            HSize = new VirtualWidePin(3, clock),
            HBurst = new VirtualWidePin(3, clock),
            HTrans = new VirtualWidePin(2, clock),
            HReady = hready
        ,   HResp = new VirtualBitPin(clock)
        };
    }
}

/// <summary>Observed AHB transfer captured by <see cref="AhbMonitor"/>.</summary>
/// <param name="IsWrite">True for write, false for read.</param>
/// <param name="Address">Byte address of beat.</param>
/// <param name="Data">Byte-lane aligned transfer bytes.</param>
/// <param name="SizeLog2">Log2(bytes) transfer size (<c>HSIZE</c>).</param>
/// <param name="Burst">Burst type (<c>HBURST</c>).</param>
/// <param name="Error">True if <c>HRESP</c> signaled ERROR.</param>
/// <param name="TimestampPs">Simulation timestamp in picoseconds.</param>
public sealed record AhbObservedTransaction(bool IsWrite, ulong Address, byte[] Data, int SizeLog2, AhbBurstType Burst, bool Error, ulong TimestampPs);

/// <summary>AMBA AHB/AHB-Lite master BFM implementing pipelined address/data phases, wrapping/incrementing bursts, <c>HREADY</c> wait states, and two-cycle <c>HRESP</c> errors.</summary>
public sealed class AhbMaster : MemoryInterfaceBase
{
    readonly AhbBus bus;
    readonly SemaphoreSlim mutex = new(1, 1);

    /// <summary>Creates an AHB master bound to <paramref name="bus"/>.</summary>
    public AhbMaster(AhbBus bus, ulong addressSpaceSize = 1UL << 32)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        Size = addressSpaceSize;
        bus.HTrans.WriteUInt64((ulong)AhbTransferType.Idle);
        bus.HSel?.Write(false);
    }

    /// <inheritdoc />
    public override ulong Size { get; }

    bool BusReady => bus.HReady.Read() && (bus.HReadyIn?.Read() ?? true);

    static ulong StepBurstAddress(ulong addr, int beatBytes, AhbBurstType burst)
    {
        int beatCount = burst switch
        {
            AhbBurstType.Wrap4 => 4,
            AhbBurstType.Wrap8 => 8,
            AhbBurstType.Wrap16 => 16,
            _ => 0
        };
        if (beatCount == 0) return addr + (ulong)beatBytes;
        ulong wrapMask = (ulong)(beatCount * beatBytes) - 1UL;
        return (addr & ~wrapMask) | ((addr + (ulong)beatBytes) & wrapMask);
    }

    /// <summary>Executes an explicit AHB burst transfer returning the read payload (for reads) and whether an <c>HRESP</c> error occurred.</summary>
    public async Task<(byte[] ReadData, bool Error)> TransferBurstAsync(
        ulong startAddress,
        bool isWrite,
        int sizeLog2,
        AhbBurstType burst,
        ReadOnlyMemory<byte> writeData,
        int beatCount,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(beatCount);
        int beatBytes = 1 << sizeLog2;
        if (beatBytes > bus.DataWidthBytes) throw new ArgumentOutOfRangeException(nameof(sizeLog2), "Transfer size exceeds HDATA width.");

        await mutex.WaitAsync(ct);
        try
        {
            byte[] readBuf = isWrite ? [] : new byte[beatCount * beatBytes];
            int wBytes = bus.DataWidthBytes;
            bool errSeen = false;

            ulong addr = startAddress;
            bus.HSel?.Write(true);
            bus.HWrite.Write(isWrite);
            bus.HSize.WriteUInt64((ulong)sizeLog2);
            bus.HBurst.WriteUInt64((ulong)burst);

            // Issue beat 0 address phase
            bus.HAddr.WriteUInt64(addr);
            bus.HTrans.WriteUInt64((ulong)AhbTransferType.NonSeq);
            while (true)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                if (!bus.IsInReset && BusReady) break;
            }

            for (int beat = 0; beat < beatCount; beat++)
            {
                int curLane = (int)(addr % (ulong)wBytes);
                if (isWrite)
                {
                    byte[] hw = new byte[wBytes];
                    int copy = Math.Min(beatBytes, writeData.Length - beat * beatBytes);
                    if (copy > 0) writeData.Span.Slice(beat * beatBytes, copy).CopyTo(hw.AsSpan(curLane));
                    bus.HWData.WriteBytes(hw);
                }

                // Pipeline next beat address phase while current beat is in data phase
                bool hasNext = beat + 1 < beatCount && !errSeen;
                ulong nextAddr = hasNext ? StepBurstAddress(addr, beatBytes, burst) : addr;
                if (hasNext)
                {
                    bus.HAddr.WriteUInt64(nextAddr);
                    bus.HTrans.WriteUInt64((ulong)AhbTransferType.Seq);
                }
                else
                {
                    bus.HTrans.WriteUInt64((ulong)AhbTransferType.Idle);
                }

                // Wait for data phase completion (handling two-cycle HRESP error protocol)
                while (true)
                {
                    await bus.Clock.RisingEdgeAsync(ct);
                    if (bus.IsInReset) continue;
                    bool hresp = bus.HResp.Read();
                    bool ready = BusReady;
                    if (hresp)
                    {
                        errSeen = true;
                        bus.HTrans.WriteUInt64((ulong)AhbTransferType.Idle);
                    }
                    if (ready) break;
                }

                if (!isWrite && !errSeen)
                {
                    byte[] hr = new byte[wBytes];
                    bus.HRData.ReadBytes(hr);
                    Array.Copy(hr, curLane, readBuf, beat * beatBytes, beatBytes);
                }

                if (errSeen) break;
                addr = nextAddr;
            }

            bus.HTrans.WriteUInt64((ulong)AhbTransferType.Idle);
            bus.HSel?.Write(false);
            return (readBuf, errSeen);
        }
        finally { mutex.Release(); }
    }

    /// <inheritdoc />
    public override async Task<byte[]> ReadAsync(ulong address, int length, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        byte[] result = new byte[length];
        int pos = 0;
        int maxBeatLog2 = System.Numerics.BitOperations.Log2((uint)bus.DataWidthBytes);
        while (pos < length)
        {
            ulong cur = address + (ulong)pos;
            int rem = length - pos;
            int szLog2 = Math.Min(maxBeatLog2, System.Numerics.BitOperations.Log2((uint)Math.Min(rem, bus.DataWidthBytes)));
            while ((cur & ((1UL << szLog2) - 1UL)) != 0 || (1 << szLog2) > rem) szLog2--;
            int step = 1 << szLog2;
            int beats = rem / step;
            var (burst, actualBeats) = beats switch
            {
                >= 16 when (cur & (ulong)(16 * step - 1)) + (ulong)(16 * step) > 0 => (AhbBurstType.Incr16, 16),
                >= 8 => (AhbBurstType.Incr8, 8),
                >= 4 => (AhbBurstType.Incr4, 4),
                1 => (AhbBurstType.Single, 1),
                _ => (AhbBurstType.Incr, beats)
            };
            var (data, err) = await TransferBurstAsync(cur, false, szLog2, burst, ReadOnlyMemory<byte>.Empty, actualBeats, ct);
            if (err) throw new IOException($"AHB read error at 0x{cur:X}.");
            data.CopyTo(result.AsSpan(pos));
            pos += actualBeats * step;
        }
        return result;
    }

    /// <inheritdoc />
    public override async Task WriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        int pos = 0;
        int maxBeatLog2 = System.Numerics.BitOperations.Log2((uint)bus.DataWidthBytes);
        while (pos < data.Length)
        {
            ulong cur = address + (ulong)pos;
            int rem = data.Length - pos;
            int szLog2 = Math.Min(maxBeatLog2, System.Numerics.BitOperations.Log2((uint)Math.Min(rem, bus.DataWidthBytes)));
            while ((cur & ((1UL << szLog2) - 1UL)) != 0 || (1 << szLog2) > rem) szLog2--;
            int step = 1 << szLog2;
            int beats = rem / step;
            var (burst, actualBeats) = beats switch
            {
                >= 16 => (AhbBurstType.Incr16, 16),
                >= 8 => (AhbBurstType.Incr8, 8),
                >= 4 => (AhbBurstType.Incr4, 4),
                1 => (AhbBurstType.Single, 1),
                _ => (AhbBurstType.Incr, beats)
            };
            var (_, err) = await TransferBurstAsync(cur, true, szLog2, burst, data.Slice(pos, actualBeats * step), actualBeats, ct);
            if (err) throw new IOException($"AHB write error at 0x{cur:X}.");
            pos += actualBeats * step;
        }
    }
}

/// <summary>Memory-backed AMBA AHB slave supporting pipelined beats, configurable <see cref="PauseGenerator"/> wait states, and two-cycle <c>HRESP</c> errors.</summary>
public class AhbSlave : IDisposable
{
    readonly AhbBus bus;
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;

    /// <summary>Creates an AHB slave bound to <paramref name="bus"/> backed by <paramref name="size"/> bytes.</summary>
    public AhbSlave(AhbBus bus, int size = 64 * 1024)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        Memory = new MemoryRegion(size);
        this.bus.HReady.Write(true);
        this.bus.HResp.Write(false);
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>Backing memory region.</summary>
    public MemoryRegion Memory { get; }

    /// <summary>Optional pause generator inserting AHB wait states (<c>HREADYOUT=0</c>).</summary>
    public PauseGenerator WaitStates { get; set; } = PauseGenerator.Never;

    /// <summary>Optional predicate returning true if an accessed address should return an AMBA two-cycle <c>HRESP=ERROR</c>.</summary>
    public Func<ulong, bool>? ErrorPredicate { get; set; }

    async Task RunAsync(CancellationToken ct)
    {
        int wBytes = bus.DataWidthBytes;
        bool activeDataPhase = false;
        bool dataWrite = false;
        ulong dataAddr = 0;
        int dataBytes = wBytes;
        int errorStage = 0; // 0=none, 1=HREADY=0+HRESP=1, 2=HREADY=1+HRESP=1
        ulong cycle = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                cycle++;
                if (bus.IsInReset)
                {
                    activeDataPhase = false;
                    errorStage = 0;
                    bus.HReady.Write(true);
                    bus.HResp.Write(false);
                    continue;
                }

                if (errorStage == 1)
                {
                    // Cycle 2 of AMBA two-cycle ERROR response
                    bus.HReady.Write(true);
                    bus.HResp.Write(true);
                    errorStage = 2;
                    continue;
                }
                if (errorStage == 2)
                {
                    bus.HReady.Write(true);
                    bus.HResp.Write(false);
                    errorStage = 0;
                    activeDataPhase = false;
                }

                if (activeDataPhase && !bus.HReady.Read())
                {
                    if (!WaitStates.ShouldPause(cycle))
                    {
                        bus.HReady.Write(true);
                        if (!dataWrite)
                        {
                            byte[] rd = new byte[wBytes];
                            int lane = (int)(dataAddr % (ulong)wBytes);
                            for (int i = 0; i < dataBytes; i++)
                                rd[lane + i] = Memory.Buffer[(int)((dataAddr + (ulong)i) % (ulong)Memory.Size)];
                            bus.HRData.WriteBytes(rd);
                        }
                    }
                    continue;
                }

                if (activeDataPhase && dataWrite && bus.HReady.Read())
                {
                    byte[] hw = new byte[wBytes];
                    bus.HWData.ReadBytes(hw);
                    int lane = (int)(dataAddr % (ulong)wBytes);
                    for (int i = 0; i < dataBytes; i++)
                        Memory.Buffer[(int)((dataAddr + (ulong)i) % (ulong)Memory.Size)] = hw[lane + i];
                }

                // Sample incoming address phase if bus is ready
                bool hsel = bus.HSel?.Read() ?? true;
                var htrans = (AhbTransferType)(byte)bus.HTrans.ReadUInt64();
                bool readyIn = bus.HReadyIn?.Read() ?? bus.HReady.Read();
                if (readyIn && hsel && htrans is AhbTransferType.NonSeq or AhbTransferType.Seq)
                {
                    dataAddr = bus.HAddr.ReadUInt64();
                    dataWrite = bus.HWrite.Read();
                    dataBytes = Math.Min(wBytes, 1 << (int)bus.HSize.ReadUInt64());
                    activeDataPhase = true;

                    if (ErrorPredicate?.Invoke(dataAddr) == true)
                    {
                        // Cycle 1 of two-cycle ERROR: HREADY=0, HRESP=1
                        bus.HReady.Write(false);
                        bus.HResp.Write(true);
                        errorStage = 1;
                    }
                    else if (WaitStates.ShouldPause(cycle))
                    {
                        bus.HReady.Write(false);
                        bus.HResp.Write(false);
                    }
                    else
                    {
                        bus.HReady.Write(true);
                        bus.HResp.Write(false);
                        if (!dataWrite)
                        {
                            byte[] rd = new byte[wBytes];
                            int lane = (int)(dataAddr % (ulong)wBytes);
                            for (int i = 0; i < dataBytes; i++)
                                rd[lane + i] = Memory.Buffer[(int)((dataAddr + (ulong)i) % (ulong)Memory.Size)];
                            bus.HRData.WriteBytes(rd);
                        }
                    }
                }
                else
                {
                    activeDataPhase = false;
                    bus.HReady.Write(true);
                    bus.HResp.Write(false);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

/// <summary>RAM target alias over <see cref="AhbSlave"/> matching SharpTestBench naming conventions.</summary>
public sealed class AhbRam : AhbSlave
{
    /// <summary>Creates an AHB RAM model backed by <paramref name="size"/> bytes.</summary>
    public AhbRam(AhbBus bus, int size = 64 * 1024) : base(bus, size) { }
}

/// <summary>Passive AHB/AHB-Lite monitor recording pipelined beat transfers.</summary>
public sealed class AhbMonitor : IDisposable
{
    readonly AhbBus bus;
    readonly List<AhbObservedTransaction> observed = [];
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;

    /// <summary>Creates and starts an AHB monitor observing <paramref name="bus"/>.</summary>
    public AhbMonitor(AhbBus bus)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>All completed AHB beat transactions observed so far.</summary>
    public IReadOnlyList<AhbObservedTransaction> Transactions => observed;

    /// <summary>Event fired on each completed AHB data phase.</summary>
    public event Action<AhbObservedTransaction>? TransactionObserved;

    async Task RunAsync(CancellationToken ct)
    {
        int wBytes = bus.DataWidthBytes;
        bool pending = false;
        ulong pAddr = 0;
        bool pWrite = false;
        int pSize = 0;
        AhbBurstType pBurst = AhbBurstType.Single;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                if (bus.IsInReset) { pending = false; continue; }

                bool hready = bus.HReady.Read();
                bool hresp = bus.HResp.Read();
                if (pending && hready)
                {
                    int len = Math.Min(wBytes, 1 << pSize);
                    int lane = (int)(pAddr % (ulong)wBytes);
                    byte[] raw = new byte[wBytes];
                    if (pWrite) bus.HWData.ReadBytes(raw);
                    else bus.HRData.ReadBytes(raw);
                    byte[] slice = new byte[len];
                    Array.Copy(raw, lane, slice, 0, len);
                    var tx = new AhbObservedTransaction(pWrite, pAddr, slice, pSize, pBurst, hresp, bus.Clock.CurrentTimePs);
                    observed.Add(tx);
                    TransactionObserved?.Invoke(tx);
                    pending = false;
                }

                if (hready && !hresp)
                {
                    bool hsel = bus.HSel?.Read() ?? true;
                    var htrans = (AhbTransferType)(byte)bus.HTrans.ReadUInt64();
                    if (hsel && htrans is AhbTransferType.NonSeq or AhbTransferType.Seq)
                    {
                        pending = true;
                        pAddr = bus.HAddr.ReadUInt64();
                        pWrite = bus.HWrite.Read();
                        pSize = (int)bus.HSize.ReadUInt64();
                        pBurst = (AhbBurstType)(byte)bus.HBurst.ReadUInt64();
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}
