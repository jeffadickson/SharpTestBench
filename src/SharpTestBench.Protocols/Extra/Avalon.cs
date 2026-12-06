namespace SharpTestBench.Protocols;

/// <summary>Intel/Altera Avalon-MM signal bundle supporting waitrequest, pipelined readdatavalid, bursts, and byteenable.</summary>
public sealed class AvalonMmBus
{
    /// <summary>Reference bus clock.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Optional reset pin.</summary>
    public IBitPin? Reset { get; init; }
    /// <summary>True when <see cref="Reset"/> is active-high.</summary>
    public bool ResetActiveHigh { get; init; }

    /// <summary>Address signal (<c>address</c>).</summary>
    public required IWideVectorPin Address { get; init; }
    /// <summary>Read request (<c>read</c>).</summary>
    public required IBitPin Read { get; init; }
    /// <summary>Write request (<c>write</c>).</summary>
    public required IBitPin Write { get; init; }
    /// <summary>Write data (<c>writedata</c>).</summary>
    public required IWideVectorPin WriteData { get; init; }
    /// <summary>Read data (<c>readdata</c>).</summary>
    public required IWideVectorPin ReadData { get; init; }
    /// <summary>Optional byte enables (<c>byteenable</c>).</summary>
    public IWideVectorPin? ByteEnable { get; init; }
    /// <summary>Optional burst length in words (<c>burstcount</c>).</summary>
    public IWideVectorPin? BurstCount { get; init; }
    /// <summary>Optional slave stall (<c>waitrequest</c>).</summary>
    public IBitPin? WaitRequest { get; init; }
    /// <summary>Optional pipelined read response valid (<c>readdatavalid</c>).</summary>
    public IBitPin? ReadDataValid { get; init; }
    /// <summary>Optional Avalon-MM 2-bit response code (<c>response</c>: 0=OKAY, 2=RESERVED, 3=DECODEERROR).</summary>
    public IWideVectorPin? Response { get; init; }

    /// <summary>Data bus width in bytes.</summary>
    public int DataWidthBytes => Math.Max(1, WriteData.Width / 8);

    /// <summary>True when <see cref="Reset"/> is asserted.</summary>
    public bool IsInReset => Reset is not null && Reset.Read() == ResetActiveHigh;

    /// <summary>Auto-wires an <see cref="AvalonMmBus"/> using <paramref name="resolver"/> and <paramref name="prefix"/>.</summary>
    public static AvalonMmBus FromPrefix(IPinResolver resolver, IProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(clock);
        return new AvalonMmBus
        {
            Clock = clock,
            Reset = reset ?? resolver.OptionalBit(prefix, "reset", "rst", "reset_n"),
            ResetActiveHigh = resetActiveHigh,
            Address = resolver.RequireWide(prefix, "address", "addr"),
            Read = resolver.RequireBit(prefix, "read"),
            Write = resolver.RequireBit(prefix, "write"),
            WriteData = resolver.RequireWide(prefix, "writedata"),
            ReadData = resolver.RequireWide(prefix, "readdata"),
            ByteEnable = resolver.OptionalWide(prefix, "byteenable"),
            BurstCount = resolver.OptionalWide(prefix, "burstcount"),
            WaitRequest = resolver.OptionalBit(prefix, "waitrequest"),
            ReadDataValid = resolver.OptionalBit(prefix, "readdatavalid"),
            Response = resolver.OptionalWide(prefix, "response")
        };
    }

    /// <summary>Creates a virtual in-memory <see cref="AvalonMmBus"/>.</summary>
    public static AvalonMmBus CreateVirtual(VirtualProtocolClock clock, int dataBits = 32, int addrBits = 32)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return new AvalonMmBus
        {
            Clock = clock,
            Address = new VirtualWidePin(addrBits, clock),
            Read = new VirtualBitPin(clock),
            Write = new VirtualBitPin(clock),
            WriteData = new VirtualWidePin(dataBits, clock),
            ReadData = new VirtualWidePin(dataBits, clock),
            ByteEnable = new VirtualWidePin(Math.Max(1, dataBits / 8), clock),
            BurstCount = new VirtualWidePin(8, clock),
            WaitRequest = new VirtualBitPin(clock),
            ReadDataValid = new VirtualBitPin(clock),
            Response = new VirtualWidePin(2, clock)
        };
    }
}

/// <summary>Observed Avalon-MM transaction captured by <see cref="AvalonMmMonitor"/>.</summary>
public sealed record AvalonMmObservedTransaction(bool IsWrite, ulong Address, byte[] Data, ulong ByteEnable, ulong TimestampPs);

/// <summary>Avalon-MM master BFM supporting <c>waitrequest</c>, pipelined <c>readdatavalid</c>, byte enables, and burst transfers.</summary>
public sealed class AvalonMmMaster : MemoryInterfaceBase
{
    readonly AvalonMmBus bus;
    readonly SemaphoreSlim mutex = new(1, 1);

    /// <summary>Creates an Avalon-MM master bound to <paramref name="bus"/>.</summary>
    public AvalonMmMaster(AvalonMmBus bus, ulong size = 1UL << 32)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        Size = size;
        bus.Read.Write(false);
        bus.Write.Write(false);
    }

    /// <inheritdoc />
    public override ulong Size { get; }

    /// <summary>When false, addresses are word-indexed (address / DataWidthBytes) matching standard Avalon-MM slaves; default is byte-addressed (<see langword="true"/>).</summary>
    public bool ByteAddressed { get; set; } = true;

    ulong EncodeAddress(ulong byteAddr) => ByteAddressed ? byteAddr : byteAddr / (ulong)bus.DataWidthBytes;

    /// <inheritdoc />
    public override async Task WriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        if (data.IsEmpty) return;
        await mutex.WaitAsync(ct);
        try
        {
            int wBytes = bus.DataWidthBytes;
            ulong alignedStart = address & ~((ulong)wBytes - 1UL);
            ulong alignedEnd = address + (ulong)data.Length;
            int totalWords = (int)((alignedEnd - alignedStart + (ulong)wBytes - 1UL) / (ulong)wBytes);
            int maxBurst = bus.BurstCount is not null ? Math.Min(totalWords, 16) : 1;

            int wordIdx = 0;
            while (wordIdx < totalWords)
            {
                int burstLen = bus.BurstCount is not null ? Math.Min(maxBurst, totalWords - wordIdx) : 1;
                for (int b = 0; b < burstLen; b++)
                {
                    ulong wordByteAddr = alignedStart + (ulong)((wordIdx + b) * wBytes);
                    byte[] beat = new byte[wBytes];
                    ulong mask = 0;
                    for (int lane = 0; lane < wBytes; lane++)
                    {
                        ulong ba = wordByteAddr + (ulong)lane;
                        if (ba >= address && ba < alignedEnd)
                        {
                            beat[lane] = data.Span[(int)(ba - address)];
                            mask |= 1UL << lane;
                        }
                    }

                    if (b == 0 || bus.BurstCount is null)
                        bus.Address.WriteUInt64(EncodeAddress(wordByteAddr));
                    bus.BurstCount?.WriteUInt64((ulong)burstLen);
                    bus.ByteEnable?.WriteUInt64(mask);
                    bus.WriteData.WriteBytes(beat);
                    bus.Write.Write(true);
                    bus.Read.Write(false);

                    while (true)
                    {
                        await bus.Clock.RisingEdgeAsync(ct);
                        if (!bus.IsInReset && !(bus.WaitRequest?.Read() ?? false)) break;
                    }
                    bus.Write.Write(false);
                }
                wordIdx += burstLen;
            }
        }
        finally { mutex.Release(); }
    }

    /// <inheritdoc />
    public override async Task<byte[]> ReadAsync(ulong address, int length, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (length == 0) return [];
        await mutex.WaitAsync(ct);
        try
        {
            int wBytes = bus.DataWidthBytes;
            ulong alignedStart = address & ~((ulong)wBytes - 1UL);
            ulong alignedEnd = address + (ulong)length;
            int totalWords = (int)((alignedEnd - alignedStart + (ulong)wBytes - 1UL) / (ulong)wBytes);
            byte[] fullBuf = new byte[totalWords * wBytes];
            int maxBurst = bus.BurstCount is not null ? Math.Min(totalWords, 16) : 1;

            int wordIdx = 0;
            while (wordIdx < totalWords)
            {
                int burstLen = bus.BurstCount is not null ? Math.Min(maxBurst, totalWords - wordIdx) : 1;
                ulong wordByteAddr = alignedStart + (ulong)(wordIdx * wBytes);
                ulong fullMask = wBytes >= 64 ? ulong.MaxValue : (1UL << wBytes) - 1UL;
                bus.Address.WriteUInt64(EncodeAddress(wordByteAddr));
                bus.BurstCount?.WriteUInt64((ulong)burstLen);
                bus.ByteEnable?.WriteUInt64(fullMask);
                bus.Write.Write(false);
                bus.Read.Write(true);

                while (true)
                {
                    await bus.Clock.RisingEdgeAsync(ct);
                    if (!bus.IsInReset && !(bus.WaitRequest?.Read() ?? false)) break;
                }
                bus.Read.Write(false);

                for (int b = 0; b < burstLen; b++)
                {
                    byte[] beat = new byte[wBytes];
                    if (bus.ReadDataValid is not null)
                    {
                        while (true)
                        {
                            await bus.Clock.RisingEdgeAsync(ct);
                            if (!bus.IsInReset && bus.ReadDataValid.Read())
                            {
                                bus.ReadData.ReadBytes(beat);
                                break;
                            }
                        }
                    }
                    else
                    {
                        bus.ReadData.ReadBytes(beat);
                        if (b + 1 < burstLen) await bus.Clock.RisingEdgeAsync(ct);
                    }
                    beat.CopyTo(fullBuf.AsSpan((wordIdx + b) * wBytes));
                }
                wordIdx += burstLen;
            }

            int startOff = (int)(address - alignedStart);
            byte[] res = new byte[length];
            Array.Copy(fullBuf, startOff, res, 0, length);
            return res;
        }
        finally { mutex.Release(); }
    }
}

/// <summary>Memory-backed Avalon-MM slave supporting <c>waitrequest</c> backpressure, pipelined <c>readdatavalid</c> latency, and burst transfers.</summary>
public class AvalonMmSlave : IDisposable
{
    readonly AvalonMmBus bus;
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;

    /// <summary>Creates and starts an Avalon-MM slave backed by <paramref name="size"/> bytes.</summary>
    public AvalonMmSlave(AvalonMmBus bus, int size = 64 * 1024, int readLatency = 1)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        ArgumentOutOfRangeException.ThrowIfNegative(readLatency);
        Memory = new MemoryRegion(size);
        ReadLatency = readLatency;
        this.bus.WaitRequest?.Write(false);
        this.bus.ReadDataValid?.Write(false);
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>Backing RAM storage.</summary>
    public MemoryRegion Memory { get; }

    /// <summary>Fixed read pipeline latency in clock cycles before asserting <c>readdatavalid</c>.</summary>
    public int ReadLatency { get; set; }

    /// <summary>Optional pause generator asserting <c>waitrequest</c>.</summary>
    public PauseGenerator WaitRequestGenerator { get; set; } = PauseGenerator.Never;

    /// <summary>Set false when master uses word addressing rather than byte addressing.</summary>
    public bool ByteAddressed { get; set; } = true;

    async Task RunAsync(CancellationToken ct)
    {
        int wBytes = bus.DataWidthBytes;
        int writeBurstRem = 0;
        ulong writeAddr = 0;
        var readPipeline = new Queue<(ulong ReadyCycle, byte[] Data)>();
        ulong cycle = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                cycle++;
                if (bus.IsInReset)
                {
                    writeBurstRem = 0;
                    readPipeline.Clear();
                    bus.WaitRequest?.Write(false);
                    bus.ReadDataValid?.Write(false);
                    continue;
                }

                // Drive read responses due this cycle
                if (readPipeline.Count > 0 && readPipeline.Peek().ReadyCycle <= cycle)
                {
                    var (_, rd) = readPipeline.Dequeue();
                    bus.ReadData.WriteBytes(rd);
                    bus.ReadDataValid?.Write(true);
                }
                else
                {
                    bus.ReadDataValid?.Write(false);
                }

                bool wasStalled = bus.WaitRequest?.Read() ?? false;
                bool nextStall = WaitRequestGenerator.ShouldPause(cycle);
                bus.WaitRequest?.Write(nextStall);
                if (wasStalled) continue;

                ulong fullMask = wBytes >= 64 ? ulong.MaxValue : (1UL << wBytes) - 1UL;
                ulong be = bus.ByteEnable?.ReadUInt64() ?? fullMask;

                if (bus.Write.Read())
                {
                    if (writeBurstRem == 0)
                    {
                        ulong rawAddr = bus.Address.ReadUInt64();
                        writeAddr = ByteAddressed ? rawAddr : rawAddr * (ulong)wBytes;
                        writeBurstRem = Math.Max(1, (int)(bus.BurstCount?.ReadUInt64() ?? 1UL));
                    }
                    byte[] wr = new byte[wBytes];
                    bus.WriteData.ReadBytes(wr);
                    for (int lane = 0; lane < wBytes; lane++)
                    {
                        if (((be >> lane) & 1UL) == 0) continue;
                        Memory.Buffer[(int)((writeAddr + (ulong)lane) % (ulong)Memory.Size)] = wr[lane];
                    }
                    writeAddr += (ulong)wBytes;
                    writeBurstRem--;
                }
                else if (bus.Read.Read())
                {
                    ulong rawAddr = bus.Address.ReadUInt64();
                    ulong baseByteAddr = ByteAddressed ? rawAddr : rawAddr * (ulong)wBytes;
                    int burst = Math.Max(1, (int)(bus.BurstCount?.ReadUInt64() ?? 1UL));
                    for (int b = 0; b < burst; b++)
                    {
                        byte[] rd = new byte[wBytes];
                        ulong cur = baseByteAddr + (ulong)(b * wBytes);
                        for (int lane = 0; lane < wBytes; lane++)
                            rd[lane] = Memory.Buffer[(int)((cur + (ulong)lane) % (ulong)Memory.Size)];
                        if (ReadLatency == 0 && b == 0)
                        {
                            bus.ReadData.WriteBytes(rd);
                            bus.ReadDataValid?.Write(true);
                        }
                        else
                        {
                            readPipeline.Enqueue((cycle + (ulong)Math.Max(1, ReadLatency + b), rd));
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

/// <summary>RAM target alias over <see cref="AvalonMmSlave"/>.</summary>
public sealed class AvalonMmRam : AvalonMmSlave
{
    /// <summary>Creates an Avalon-MM RAM target backed by <paramref name="size"/> bytes.</summary>
    public AvalonMmRam(AvalonMmBus bus, int size = 64 * 1024, int readLatency = 1) : base(bus, size, readLatency) { }
}

/// <summary>Passive Avalon-MM bus monitor capturing accepted writes and completed reads.</summary>
public sealed class AvalonMmMonitor : IDisposable
{
    readonly AvalonMmBus bus;
    readonly List<AvalonMmObservedTransaction> observed = [];
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;

    /// <summary>Creates and starts an Avalon-MM monitor.</summary>
    public AvalonMmMonitor(AvalonMmBus bus)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>Observed transactions.</summary>
    public IReadOnlyList<AvalonMmObservedTransaction> Transactions => observed;

    async Task RunAsync(CancellationToken ct)
    {
        int wBytes = bus.DataWidthBytes;
        var pendingReads = new Queue<(ulong Addr, ulong Mask)>();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                if (bus.IsInReset) { pendingReads.Clear(); continue; }
                bool wait = bus.WaitRequest?.Read() ?? false;
                ulong be = bus.ByteEnable?.ReadUInt64() ?? (wBytes >= 64 ? ulong.MaxValue : (1UL << wBytes) - 1UL);
                if (!wait && bus.Write.Read())
                {
                    byte[] wr = new byte[wBytes];
                    bus.WriteData.ReadBytes(wr);
                    observed.Add(new AvalonMmObservedTransaction(true, bus.Address.ReadUInt64(), wr, be, bus.Clock.CurrentTimePs));
                }
                if (!wait && bus.Read.Read())
                {
                    int burst = Math.Max(1, (int)(bus.BurstCount?.ReadUInt64() ?? 1UL));
                    ulong addr = bus.Address.ReadUInt64();
                    for (int b = 0; b < burst; b++)
                        pendingReads.Enqueue((addr + (ulong)(b * wBytes), be));
                }
                if ((bus.ReadDataValid?.Read() ?? false) && pendingReads.Count > 0)
                {
                    var (addr, mask) = pendingReads.Dequeue();
                    byte[] rd = new byte[wBytes];
                    bus.ReadData.ReadBytes(rd);
                    observed.Add(new AvalonMmObservedTransaction(false, addr, rd, mask, bus.Clock.CurrentTimePs));
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

/// <summary>Intel/Altera Avalon-ST streaming signal bundle supporting ready/valid, SOP/EOP, <c>empty</c>, <c>channel</c>, and <c>error</c>.</summary>
public sealed class AvalonStBus
{
    /// <summary>Reference streaming clock.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Optional reset pin.</summary>
    public IBitPin? Reset { get; init; }
    /// <summary>True when <see cref="Reset"/> is active-high.</summary>
    public bool ResetActiveHigh { get; init; }

    /// <summary>Stream beat data (<c>data</c>).</summary>
    public required IWideVectorPin Data { get; init; }
    /// <summary>Beat valid (<c>valid</c>).</summary>
    public required IBitPin Valid { get; init; }
    /// <summary>Optional backpressure ready (<c>ready</c>).</summary>
    public IBitPin? Ready { get; init; }
    /// <summary>Optional start of packet (<c>startofpacket</c>).</summary>
    public IBitPin? StartOfPacket { get; init; }
    /// <summary>Optional end of packet (<c>endofpacket</c>).</summary>
    public IBitPin? EndOfPacket { get; init; }
    /// <summary>Optional empty symbol count on <c>endofpacket</c> beat (<c>empty</c>).</summary>
    public IWideVectorPin? Empty { get; init; }
    /// <summary>Optional channel selector (<c>channel</c>).</summary>
    public IWideVectorPin? Channel { get; init; }
    /// <summary>Optional per-packet error bits (<c>error</c>).</summary>
    public IWideVectorPin? Error { get; init; }

    /// <summary>Beat data width in bytes.</summary>
    public int DataWidthBytes => Math.Max(1, Data.Width / 8);

    /// <summary>True when <see cref="Reset"/> is asserted.</summary>
    public bool IsInReset => Reset is not null && Reset.Read() == ResetActiveHigh;

    /// <summary>Auto-wires an <see cref="AvalonStBus"/> using <paramref name="resolver"/> and <paramref name="prefix"/>.</summary>
    public static AvalonStBus FromPrefix(IPinResolver resolver, IProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(clock);
        return new AvalonStBus
        {
            Clock = clock,
            Reset = reset ?? resolver.OptionalBit(prefix, "reset", "rst", "reset_n"),
            ResetActiveHigh = resetActiveHigh,
            Data = resolver.RequireWide(prefix, "data"),
            Valid = resolver.RequireBit(prefix, "valid"),
            Ready = resolver.OptionalBit(prefix, "ready"),
            StartOfPacket = resolver.OptionalBit(prefix, "startofpacket", "sop"),
            EndOfPacket = resolver.OptionalBit(prefix, "endofpacket", "eop"),
            Empty = resolver.OptionalWide(prefix, "empty"),
            Channel = resolver.OptionalWide(prefix, "channel"),
            Error = resolver.OptionalWide(prefix, "error")
        };
    }

    /// <summary>Creates a virtual in-memory <see cref="AvalonStBus"/>.</summary>
    public static AvalonStBus CreateVirtual(VirtualProtocolClock clock, int dataBits = 64, int channelBits = 8)
    {
        ArgumentNullException.ThrowIfNull(clock);
        int emptyBits = Math.Max(1, System.Numerics.BitOperations.Log2((uint)Math.Max(2, dataBits / 8)));
        return new AvalonStBus
        {
            Clock = clock,
            Data = new VirtualWidePin(dataBits, clock),
            Valid = new VirtualBitPin(clock),
            Ready = new VirtualBitPin(clock) { Value = true },
            StartOfPacket = new VirtualBitPin(clock),
            EndOfPacket = new VirtualBitPin(clock),
            Empty = new VirtualWidePin(emptyBits, clock),
            Channel = new VirtualWidePin(channelBits, clock),
            Error = new VirtualWidePin(4, clock)
        };
    }
}

/// <summary>Packet transferred over <see cref="AvalonStBus"/> carrying payload bytes, <c>Channel</c>, and <c>Error</c>.</summary>
public sealed class AvalonStFrame
{
    /// <summary>Creates an Avalon-ST frame.</summary>
    public AvalonStFrame(byte[] data, ulong channel = 0, ulong error = 0)
    {
        Data = (byte[])(data ?? throw new ArgumentNullException(nameof(data))).Clone();
        Channel = channel;
        Error = error;
    }

    /// <summary>Packet payload bytes.</summary>
    public byte[] Data { get; }

    /// <summary>Channel index associated with this packet.</summary>
    public ulong Channel { get; }

    /// <summary>Error code observed on <c>endofpacket</c>.</summary>
    public ulong Error { get; }
}

/// <summary>Queued Avalon-ST streaming packet source BFM.</summary>
public sealed class AvalonStSource : IDisposable
{
    readonly AvalonStBus bus;
    readonly Queue<AvalonStFrame> queue = new();
    readonly CancellationTokenSource cts = new();
    Task? workerTask;
    bool active;
    TaskCompletionSource? idleWaiter;

    /// <summary>Creates an Avalon-ST source driving <paramref name="bus"/>.</summary>
    public AvalonStSource(AvalonStBus bus)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        ClearSignals();
    }

    /// <summary>Optional pause schedule introducing idle cycles (<c>valid=0</c>).</summary>
    public PauseGenerator PauseGenerator { get; set; } = PauseGenerator.Never;

    /// <summary>True when all queued packets have finished transmission.</summary>
    public bool Idle => !active && queue.Count == 0;

    /// <summary>Enqueues an <see cref="AvalonStFrame"/> without blocking.</summary>
    public void SendNowait(AvalonStFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        workerTask ??= RunAsync(cts.Token);
        queue.Enqueue(frame);
    }

    /// <summary>Waits until all queued packets complete transmission.</summary>
    public async Task WaitIdleAsync(CancellationToken ct = default)
    {
        if (Idle) return;
        idleWaiter ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = ct.Register(static s => ((TaskCompletionSource)s!).TrySetCanceled(), idleWaiter);
        await idleWaiter.Task;
    }

    void ClearSignals()
    {
        bus.Valid.Write(false);
        bus.StartOfPacket?.Write(false);
        bus.EndOfPacket?.Write(false);
        bus.Empty?.WriteUInt64(0);
    }

    async Task RunAsync(CancellationToken ct)
    {
        int wBytes = bus.DataWidthBytes;
        ulong cycle = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (queue.Count == 0)
                {
                    active = false;
                    ClearSignals();
                    idleWaiter?.TrySetResult();
                    idleWaiter = null;
                    await bus.Clock.RisingEdgeAsync(ct);
                    cycle++;
                    continue;
                }

                active = true;
                var frame = queue.Dequeue();
                int beats = Math.Max(1, (frame.Data.Length + wBytes - 1) / wBytes);
                for (int b = 0; b < beats; b++)
                {
                    while (PauseGenerator.ShouldPause(cycle) || bus.IsInReset)
                    {
                        bus.Valid.Write(false);
                        await bus.Clock.RisingEdgeAsync(ct);
                        cycle++;
                    }
                    int offset = b * wBytes;
                    int validCount = Math.Clamp(frame.Data.Length - offset, 0, wBytes);
                    byte[] beat = new byte[wBytes];
                    if (validCount > 0) Array.Copy(frame.Data, offset, beat, 0, validCount);
                    bool sop = b == 0;
                    bool eop = b == beats - 1;
                    int empty = eop ? (wBytes - (frame.Data.Length == 0 ? 0 : validCount)) : 0;

                    bus.Data.WriteBytes(beat);
                    bus.StartOfPacket?.Write(sop);
                    bus.EndOfPacket?.Write(eop);
                    bus.Empty?.WriteUInt64((ulong)empty);
                    bus.Channel?.WriteUInt64(frame.Channel);
                    bus.Error?.WriteUInt64(eop ? frame.Error : 0UL);
                    bus.Valid.Write(true);

                    while (true)
                    {
                        await bus.Clock.RisingEdgeAsync(ct);
                        cycle++;
                        if (!bus.IsInReset && (bus.Ready?.Read() ?? true)) break;
                    }
                }
                ClearSignals();
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

/// <summary>Queued Avalon-ST streaming packet sink BFM.</summary>
public sealed class AvalonStSink : IDisposable
{
    readonly AvalonStBus bus;
    readonly Queue<AvalonStFrame> rxQueue = new();
    readonly List<TaskCompletionSource> waiters = [];
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;

    /// <summary>Creates and starts an Avalon-ST sink consuming from <paramref name="bus"/>.</summary>
    public AvalonStSink(AvalonStBus bus)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        this.bus.Ready?.Write(true);
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>Optional pause schedule de-asserting <c>ready</c>.</summary>
    public PauseGenerator PauseGenerator { get; set; } = PauseGenerator.Never;

    /// <summary>Number of received packets waiting in queue.</summary>
    public int Count => rxQueue.Count;

    /// <summary>Asynchronously awaits and dequeues the next received <see cref="AvalonStFrame"/>.</summary>
    public async Task<AvalonStFrame> RecvAsync(CancellationToken ct = default)
    {
        while (rxQueue.Count == 0)
        {
            ct.ThrowIfCancellationRequested();
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            waiters.Add(tcs);
            using var reg = ct.Register(static s => ((TaskCompletionSource)s!).TrySetCanceled(), tcs);
            await tcs.Task;
        }
        return rxQueue.Dequeue();
    }

    async Task RunAsync(CancellationToken ct)
    {
        int wBytes = bus.DataWidthBytes;
        var buf = new List<byte>();
        ulong chan = 0;
        ulong cycle = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                bool readyNow = !PauseGenerator.ShouldPause(cycle) && !bus.IsInReset;
                bus.Ready?.Write(readyNow);
                await bus.Clock.RisingEdgeAsync(ct);
                cycle++;
                if (bus.IsInReset) { buf.Clear(); continue; }
                if (!readyNow || !bus.Valid.Read()) continue;

                bool sop = bus.StartOfPacket?.Read() ?? (buf.Count == 0);
                bool eop = bus.EndOfPacket?.Read() ?? true;
                int empty = eop ? (int)(bus.Empty?.ReadUInt64() ?? 0UL) : 0;
                ulong ch = bus.Channel?.ReadUInt64() ?? 0UL;
                ulong err = eop ? (bus.Error?.ReadUInt64() ?? 0UL) : 0UL;

                if (sop) { buf.Clear(); chan = ch; }
                byte[] beat = new byte[wBytes];
                bus.Data.ReadBytes(beat);
                int validCount = Math.Max(0, wBytes - empty);
                for (int i = 0; i < validCount; i++) buf.Add(beat[i]);

                if (eop)
                {
                    rxQueue.Enqueue(new AvalonStFrame([.. buf], chan, err));
                    buf.Clear();
                    var w = waiters.ToArray();
                    waiters.Clear();
                    foreach (var item in w) item.TrySetResult();
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

/// <summary>Passive Avalon-ST packet monitor observing accepted <c>valid</c> &amp; <c>ready</c> transfers.</summary>
public sealed class AvalonStMonitor : IDisposable
{
    readonly AvalonStBus bus;
    readonly List<AvalonStFrame> frames = [];
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;

    /// <summary>Creates and starts an Avalon-ST monitor.</summary>
    public AvalonStMonitor(AvalonStBus bus)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>All complete packets captured so far.</summary>
    public IReadOnlyList<AvalonStFrame> Frames => frames;

    async Task RunAsync(CancellationToken ct)
    {
        int wBytes = bus.DataWidthBytes;
        var buf = new List<byte>();
        ulong chan = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                if (bus.IsInReset) { buf.Clear(); continue; }
                if (!bus.Valid.Read() || !(bus.Ready?.Read() ?? true)) continue;
                bool sop = bus.StartOfPacket?.Read() ?? (buf.Count == 0);
                bool eop = bus.EndOfPacket?.Read() ?? true;
                int empty = eop ? (int)(bus.Empty?.ReadUInt64() ?? 0UL) : 0;
                ulong ch = bus.Channel?.ReadUInt64() ?? 0UL;
                ulong err = eop ? (bus.Error?.ReadUInt64() ?? 0UL) : 0UL;
                if (sop) { buf.Clear(); chan = ch; }
                byte[] beat = new byte[wBytes];
                bus.Data.ReadBytes(beat);
                int valid = Math.Max(0, wBytes - empty);
                for (int i = 0; i < valid; i++) buf.Add(beat[i]);
                if (eop) { frames.Add(new AvalonStFrame([.. buf], chan, err)); buf.Clear(); }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}
