using System.Numerics;

namespace SharpTestBench.Protocols;

/// <summary>AXI protocol version supported by wide pipelined AXI masters and slaves.</summary>
public enum AxiProtocolVersion
{
    /// <summary>AMBA AXI4 (up to 256 beats per burst, no WID).</summary>
    Axi4,
    /// <summary>AMBA AXI3 (up to 16 beats per burst, drives WID on write data channel).</summary>
    Axi3
}

/// <summary>Optional burst and sideband attributes for AXI4/AXI3 transactions.</summary>
public sealed record AxiBurstOptions(
    ulong? Id = null,
    Axi4BurstType Burst = Axi4BurstType.Incr,
    int? SizeLog2 = null,
    byte Lock = 0,
    byte Cache = 0,
    byte Prot = 0,
    byte Qos = 0,
    byte Region = 0,
    BigInteger? User = null);

/// <summary>Result of a wide AXI write operation covering one or more burst splits.</summary>
/// <param name="Address">Start byte address.</param>
/// <param name="Length">Total written byte length.</param>
/// <param name="Response">Aggregate worst-case AXI response across all splits.</param>
/// <param name="Id">Transaction ID used on AW/B.</param>
public readonly record struct AxiWideWriteResult(ulong Address, int Length, AxiResponse Response, ulong Id);

/// <summary>Result of a wide AXI read operation covering one or more burst splits.</summary>
/// <param name="Address">Start byte address.</param>
/// <param name="Data">Reassembled byte array read from the bus.</param>
/// <param name="Responses">Per-beat AXI responses across all splits.</param>
/// <param name="Id">Transaction ID used on AR/R.</param>
public sealed record AxiWideReadResult(ulong Address, byte[] Data, IReadOnlyList<AxiResponse> Responses, ulong Id);

/// <summary>Observed AXI4/AXI3 transaction captured passively by <see cref="AxiMonitor"/>.</summary>
public sealed record AxiObservedTransaction(
    bool IsWrite,
    ulong Id,
    ulong Address,
    byte[] Data,
    AxiResponse Response,
    ulong SimTimeStart,
    ulong SimTimeEnd);

/// <summary>Arbitrary-width 5-channel AMBA AXI4/AXI3 signal bundle with optional sidebands and <c>FromPrefix</c> discovery.</summary>
public sealed class AxiWideBus
{
    /// <summary>Shared AXI clock.</summary>
    public required IProtocolClock Clock { get; init; }

    /// <summary>Optional reset signal.</summary>
    public IBitPin? Reset { get; init; }

    /// <summary>Whether <see cref="Reset"/> is active-high (true = active-high <c>rst</c>, false = active-low <c>aresetn</c>).</summary>
    public bool ResetActiveHigh { get; init; }

    // Write Address (AW)
    /// <summary>Write address ID (<c>AWID</c>), optional for ID-less interfaces.</summary>
    public IWideVectorPin? AwId { get; init; }
    /// <summary>Write address (<c>AWADDR</c>).</summary>
    public required IWideVectorPin AwAddr { get; init; }
    /// <summary>Write burst length minus 1 (<c>AWLEN</c>).</summary>
    public required IWideVectorPin AwLen { get; init; }
    /// <summary>Write beat size log2 (<c>AWSIZE</c>).</summary>
    public required IWideVectorPin AwSize { get; init; }
    /// <summary>Write burst type (<c>AWBURST</c>).</summary>
    public required IWideVectorPin AwBurst { get; init; }
    /// <summary>Optional write lock (<c>AWLOCK</c>).</summary>
    public IWideVectorPin? AwLock { get; init; }
    /// <summary>Optional write cache attributes (<c>AWCACHE</c>).</summary>
    public IWideVectorPin? AwCache { get; init; }
    /// <summary>Optional write protection attributes (<c>AWPROT</c>).</summary>
    public IWideVectorPin? AwProt { get; init; }
    /// <summary>Optional write QoS (<c>AWQOS</c>).</summary>
    public IWideVectorPin? AwQos { get; init; }
    /// <summary>Optional write region (<c>AWREGION</c>).</summary>
    public IWideVectorPin? AwRegion { get; init; }
    /// <summary>Optional write address user sideband (<c>AWUSER</c>).</summary>
    public IWideVectorPin? AwUser { get; init; }
    /// <summary>Write address valid (<c>AWVALID</c>).</summary>
    public required IBitPin AwValid { get; init; }
    /// <summary>Write address ready (<c>AWREADY</c>).</summary>
    public required IBitPin AwReady { get; init; }

    // Write Data (W)
    /// <summary>Optional AXI3 write data ID (<c>WID</c>).</summary>
    public IWideVectorPin? WId { get; init; }
    /// <summary>Write data (<c>WDATA</c>, arbitrary width 8..4096 bits).</summary>
    public required IWideVectorPin WData { get; init; }
    /// <summary>Write byte strobes (<c>WSTRB</c>).</summary>
    public required IWideVectorPin WStrb { get; init; }
    /// <summary>Write last beat (<c>WLAST</c>).</summary>
    public required IBitPin WLast { get; init; }
    /// <summary>Optional write user sideband (<c>WUSER</c>).</summary>
    public IWideVectorPin? WUser { get; init; }
    /// <summary>Write data valid (<c>WVALID</c>).</summary>
    public required IBitPin WValid { get; init; }
    /// <summary>Write data ready (<c>WREADY</c>).</summary>
    public required IBitPin WReady { get; init; }

    // Write Response (B)
    /// <summary>Optional write response ID (<c>BID</c>).</summary>
    public IWideVectorPin? BId { get; init; }
    /// <summary>Write response (<c>BRESP</c>).</summary>
    public required IWideVectorPin BResp { get; init; }
    /// <summary>Optional write response user sideband (<c>BUSER</c>).</summary>
    public IWideVectorPin? BUser { get; init; }
    /// <summary>Write response valid (<c>BVALID</c>).</summary>
    public required IBitPin BValid { get; init; }
    /// <summary>Write response ready (<c>BREADY</c>).</summary>
    public required IBitPin BReady { get; init; }

    // Read Address (AR)
    /// <summary>Optional read address ID (<c>ARID</c>).</summary>
    public IWideVectorPin? ArId { get; init; }
    /// <summary>Read address (<c>ARADDR</c>).</summary>
    public required IWideVectorPin ArAddr { get; init; }
    /// <summary>Read burst length minus 1 (<c>ARLEN</c>).</summary>
    public required IWideVectorPin ArLen { get; init; }
    /// <summary>Read beat size log2 (<c>ARSIZE</c>).</summary>
    public required IWideVectorPin ArSize { get; init; }
    /// <summary>Read burst type (<c>ARBURST</c>).</summary>
    public required IWideVectorPin ArBurst { get; init; }
    /// <summary>Optional read lock (<c>ARLOCK</c>).</summary>
    public IWideVectorPin? ArLock { get; init; }
    /// <summary>Optional read cache attributes (<c>ARCACHE</c>).</summary>
    public IWideVectorPin? ArCache { get; init; }
    /// <summary>Optional read protection attributes (<c>ARPROT</c>).</summary>
    public IWideVectorPin? ArProt { get; init; }
    /// <summary>Optional read QoS (<c>ARQOS</c>).</summary>
    public IWideVectorPin? ArQos { get; init; }
    /// <summary>Optional read region (<c>ARREGION</c>).</summary>
    public IWideVectorPin? ArRegion { get; init; }
    /// <summary>Optional read address user sideband (<c>ARUSER</c>).</summary>
    public IWideVectorPin? ArUser { get; init; }
    /// <summary>Read address valid (<c>ARVALID</c>).</summary>
    public required IBitPin ArValid { get; init; }
    /// <summary>Read address ready (<c>ARREADY</c>).</summary>
    public required IBitPin ArReady { get; init; }

    // Read Data (R)
    /// <summary>Optional read response ID (<c>RID</c>).</summary>
    public IWideVectorPin? RId { get; init; }
    /// <summary>Read data (<c>RDATA</c>).</summary>
    public required IWideVectorPin RData { get; init; }
    /// <summary>Read response (<c>RRESP</c>).</summary>
    public required IWideVectorPin RResp { get; init; }
    /// <summary>Read last beat (<c>RLAST</c>).</summary>
    public required IBitPin RLast { get; init; }
    /// <summary>Optional read user sideband (<c>RUSER</c>).</summary>
    public IWideVectorPin? RUser { get; init; }
    /// <summary>Read data valid (<c>RVALID</c>).</summary>
    public required IBitPin RValid { get; init; }
    /// <summary>Read data ready (<c>RREADY</c>).</summary>
    public required IBitPin RReady { get; init; }

    /// <summary>Data bus width in bytes.</summary>
    public int BusBytes
    {
        get
        {
            if (WData.Width % 8 != 0 || WStrb.Width != WData.Width / 8)
                throw new InvalidOperationException($"WStrb width ({WStrb.Width}) must equal WData/8 ({WData.Width / 8}).");
            return WStrb.Width;
        }
    }

    /// <summary>True when <see cref="Reset"/> is currently asserted.</summary>
    public bool IsInReset => Reset is not null && (Reset.Read() == ResetActiveHigh);

    /// <summary>Automatically wires an <see cref="AxiWideBus"/> from named signals using <paramref name="resolver"/> and <paramref name="prefix"/>.</summary>
    public static AxiWideBus FromPrefix(IPinResolver resolver, IProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(clock);
        IBitPin? rst = reset ?? resolver.OptionalBit(prefix, "aresetn", "rst_n", "reset_n", "rst", "reset");
        return new AxiWideBus
        {
            Clock = clock,
            Reset = rst,
            ResetActiveHigh = resetActiveHigh,
            AwId = resolver.OptionalWide(prefix, "awid"),
            AwAddr = resolver.RequireWide(prefix, "awaddr"),
            AwLen = resolver.RequireWide(prefix, "awlen"),
            AwSize = resolver.RequireWide(prefix, "awsize"),
            AwBurst = resolver.RequireWide(prefix, "awburst"),
            AwLock = resolver.OptionalWide(prefix, "awlock"),
            AwCache = resolver.OptionalWide(prefix, "awcache"),
            AwProt = resolver.OptionalWide(prefix, "awprot"),
            AwQos = resolver.OptionalWide(prefix, "awqos"),
            AwRegion = resolver.OptionalWide(prefix, "awregion"),
            AwUser = resolver.OptionalWide(prefix, "awuser"),
            AwValid = resolver.RequireBit(prefix, "awvalid"),
            AwReady = resolver.RequireBit(prefix, "awready"),
            WId = resolver.OptionalWide(prefix, "wid"),
            WData = resolver.RequireWide(prefix, "wdata"),
            WStrb = resolver.RequireWide(prefix, "wstrb"),
            WLast = resolver.RequireBit(prefix, "wlast"),
            WUser = resolver.OptionalWide(prefix, "wuser"),
            WValid = resolver.RequireBit(prefix, "wvalid"),
            WReady = resolver.RequireBit(prefix, "wready"),
            BId = resolver.OptionalWide(prefix, "bid"),
            BResp = resolver.RequireWide(prefix, "bresp"),
            BUser = resolver.OptionalWide(prefix, "buser"),
            BValid = resolver.RequireBit(prefix, "bvalid"),
            BReady = resolver.RequireBit(prefix, "bready"),
            ArId = resolver.OptionalWide(prefix, "arid"),
            ArAddr = resolver.RequireWide(prefix, "araddr"),
            ArLen = resolver.RequireWide(prefix, "arlen"),
            ArSize = resolver.RequireWide(prefix, "arsize"),
            ArBurst = resolver.RequireWide(prefix, "arburst"),
            ArLock = resolver.OptionalWide(prefix, "arlock"),
            ArCache = resolver.OptionalWide(prefix, "arcache"),
            ArProt = resolver.OptionalWide(prefix, "arprot"),
            ArQos = resolver.OptionalWide(prefix, "arqos"),
            ArRegion = resolver.OptionalWide(prefix, "arregion"),
            ArUser = resolver.OptionalWide(prefix, "aruser"),
            ArValid = resolver.RequireBit(prefix, "arvalid"),
            ArReady = resolver.RequireBit(prefix, "arready"),
            RId = resolver.OptionalWide(prefix, "rid"),
            RData = resolver.RequireWide(prefix, "rdata"),
            RResp = resolver.RequireWide(prefix, "rresp"),
            RLast = resolver.RequireBit(prefix, "rlast"),
            RUser = resolver.OptionalWide(prefix, "ruser"),
            RValid = resolver.RequireBit(prefix, "rvalid"),
            RReady = resolver.RequireBit(prefix, "rready")
        };
    }

    /// <summary>Automatically wires an <see cref="AxiWideBus"/> from a live HDL scope.</summary>
    public static AxiWideBus FromPrefix(HdlObject scope, IProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
        => FromPrefix(new HdlPinResolver(scope), clock, prefix, reset, resetActiveHigh);

    /// <summary>Automatically wires an <see cref="AxiWideBus"/> from a <see cref="DirectSimSession"/>.</summary>
    public static AxiWideBus FromPrefix(DirectSimSession session, DirectProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
        => FromPrefix(new DirectPinResolver(session, clock), clock, prefix, reset, resetActiveHigh);
}

internal static class AxiBurstSplitter
{
    public readonly record struct BeatWord(BigInteger Data, BigInteger Strobe, bool Last);

    public readonly record struct BurstSegment(
        ulong Id,
        ulong Address,
        int BeatCount,
        int SizeLog2,
        Axi4BurstType Burst,
        byte Lock,
        byte Cache,
        byte Prot,
        byte Qos,
        byte Region,
        BigInteger User,
        int DataOffset,
        int ByteLength,
        List<BeatWord>? WriteBeats);

    public static List<BurstSegment> SplitWrite(
        ulong startAddress,
        ReadOnlySpan<byte> data,
        ulong id,
        AxiBurstOptions options,
        int busBytes,
        AxiProtocolVersion version)
    {
        int maxBeats = version == AxiProtocolVersion.Axi3 ? 16 : 256;
        int maxSizeLog2 = BitOperations.Log2((uint)busBytes);
        int sizeLog2 = options.SizeLog2.HasValue ? Math.Min(options.SizeLog2.Value, maxSizeLog2) : maxSizeLog2;
        int beatBytes = 1 << sizeLog2;
        var segments = new List<BurstSegment>();

        if (data.Length == 0) return segments;

        int pos = 0;
        ulong curAddr = startAddress;
        while (pos < data.Length)
        {
            ulong alignedStart = (curAddr / (ulong)beatBytes) * (ulong)beatBytes;
            int remainingBytes = data.Length - pos;

            int maxBurstBytes = maxBeats * beatBytes;
            int bytesTo4Kb = (int)(4096UL - (curAddr & 0xFFFUL));
            int firstBeatRoom = beatBytes - (int)(curAddr - alignedStart);
            int maxSpan = options.Burst == Axi4BurstType.Fixed ? firstBeatRoom : Math.Min(maxBurstBytes, bytesTo4Kb);
            int segBytes = Math.Min(remainingBytes, maxSpan);

            int beatCount;
            if (options.Burst == Axi4BurstType.Fixed)
            {
                beatCount = 1;
            }
            else
            {
                ulong endByte = curAddr + (ulong)segBytes - 1UL;
                ulong alignedEnd = (endByte / (ulong)beatBytes) * (ulong)beatBytes;
                beatCount = (int)(((alignedEnd - alignedStart) / (ulong)beatBytes) + 1UL);
                if (beatCount > maxBeats)
                {
                    beatCount = maxBeats;
                    segBytes = (maxBeats * beatBytes) - (int)(curAddr - alignedStart);
                }
            }

            var beats = new List<BeatWord>(beatCount);
            int segPos = pos;
            for (int b = 0; b < beatCount; b++)
            {
                ulong beatAddr = Axi4Addressing.ComputeBeatAddress(curAddr, b, beatCount, sizeLog2, options.Burst);
                ulong beatAligned = (beatAddr / (ulong)beatBytes) * (ulong)beatBytes;
                ulong busBase = (beatAddr / (ulong)busBytes) * (ulong)busBytes;

                BigInteger word = BigInteger.Zero;
                BigInteger strb = BigInteger.Zero;
                int startLane = (int)(beatAddr - busBase);
                int endBeatLane = (int)((beatAligned + (ulong)beatBytes) - busBase);
                for (int lane = startLane; lane < endBeatLane && segPos < pos + segBytes; lane++)
                {
                    byte val = data[segPos++];
                    word |= new BigInteger(val) << (lane * 8);
                    strb |= BigInteger.One << lane;
                }
                beats.Add(new BeatWord(word, strb, b == beatCount - 1));
            }

            segments.Add(new BurstSegment(
                id, curAddr, beatCount, sizeLog2, options.Burst,
                options.Lock, options.Cache, options.Prot, options.Qos, options.Region,
                options.User ?? BigInteger.Zero, pos, segBytes, beats));

            pos += segBytes;
            if (options.Burst != Axi4BurstType.Fixed)
                curAddr += (ulong)segBytes;
        }
        return segments;
    }

    public static List<BurstSegment> SplitRead(
        ulong startAddress,
        int length,
        ulong id,
        AxiBurstOptions options,
        int busBytes,
        AxiProtocolVersion version)
    {
        int maxBeats = version == AxiProtocolVersion.Axi3 ? 16 : 256;
        int maxSizeLog2 = BitOperations.Log2((uint)busBytes);
        int sizeLog2 = options.SizeLog2.HasValue ? Math.Min(options.SizeLog2.Value, maxSizeLog2) : maxSizeLog2;
        int beatBytes = 1 << sizeLog2;
        var segments = new List<BurstSegment>();

        int pos = 0;
        ulong curAddr = startAddress;
        while (pos < length)
        {
            ulong alignedStart = (curAddr / (ulong)beatBytes) * (ulong)beatBytes;
            int remainingBytes = length - pos;

            int maxBurstBytes = maxBeats * beatBytes;
            int bytesTo4Kb = (int)(4096UL - (curAddr & 0xFFFUL));
            int firstBeatRoom = beatBytes - (int)(curAddr - alignedStart);
            int maxSpan = options.Burst == Axi4BurstType.Fixed ? firstBeatRoom : Math.Min(maxBurstBytes, bytesTo4Kb);
            int segBytes = Math.Min(remainingBytes, maxSpan);

            int beatCount;
            if (options.Burst == Axi4BurstType.Fixed)
            {
                beatCount = 1;
            }
            else
            {
                ulong endByte = curAddr + (ulong)segBytes - 1UL;
                ulong alignedEnd = (endByte / (ulong)beatBytes) * (ulong)beatBytes;
                beatCount = (int)(((alignedEnd - alignedStart) / (ulong)beatBytes) + 1UL);
                if (beatCount > maxBeats)
                {
                    beatCount = maxBeats;
                    segBytes = (maxBeats * beatBytes) - (int)(curAddr - alignedStart);
                }
            }

            segments.Add(new BurstSegment(
                id, curAddr, beatCount, sizeLog2, options.Burst,
                options.Lock, options.Cache, options.Prot, options.Qos, options.Region,
                options.User ?? BigInteger.Zero, pos, segBytes, null));

            pos += segBytes;
            if (options.Burst != Axi4BurstType.Fixed)
                curAddr += (ulong)segBytes;
        }
        return segments;
    }
}

/// <summary>Pipelined, arbitrary-width AXI4/AXI3 write master driving AW, W, and B channels concurrently with automatic burst splitting.</summary>
public sealed class AxiWriteMaster : IDisposable
{
    readonly AxiWideBus bus;
    readonly AxiProtocolVersion version;
    readonly Axi4ProtocolChecker? checker;
    readonly int busBytes;

    readonly Queue<AxiBurstSplitter.BurstSegment> awQueue = new();
    readonly Queue<(ulong Id, AxiBurstSplitter.BeatWord Beat)> wQueue = new();
    readonly Dictionary<ulong, Queue<Action<AxiResponse>>> bWaitersById = [];
    readonly List<TaskCompletionSource> idleWaiters = [];

    ulong nextAutoId;
    int activeOps;
    bool started;
    readonly CancellationTokenSource internalCts = new();
    Task? awTask, wTask, bTask;

    /// <summary>Creates a pipelined AXI write master bound to <paramref name="bus"/>.</summary>
    public AxiWriteMaster(
        AxiWideBus bus,
        AxiProtocolVersion version = AxiProtocolVersion.Axi4,
        Axi4ProtocolChecker? checker = null)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        this.version = version;
        this.checker = checker;
        busBytes = bus.BusBytes;
        this.bus.AwValid.Write(false);
        this.bus.WValid.Write(false);
        this.bus.BReady.Write(false);
    }

    /// <summary>Pause generator inserted on the AW channel (<c>AWVALID</c>).</summary>
    public PauseGenerator AwPause { get; set; } = PauseGenerator.Never;

    /// <summary>Pause generator inserted on the W channel (<c>WVALID</c>).</summary>
    public PauseGenerator WPause { get; set; } = PauseGenerator.Never;

    /// <summary>Pause generator inserted on the B channel (<c>BREADY</c> backpressure).</summary>
    public PauseGenerator BPause { get; set; } = PauseGenerator.Never;

    /// <summary>True when no write transactions are pending or in flight.</summary>
    public bool Idle => activeOps == 0 && awQueue.Count == 0 && wQueue.Count == 0;

    /// <summary>Initiates a pipelined non-blocking write operation returning a task that completes when all split bursts finish.</summary>
    public Task<AxiWideWriteResult> InitWrite(
        ulong address,
        ReadOnlyMemory<byte> data,
        AxiBurstOptions? options = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        EnsureStarted();
        options ??= new AxiBurstOptions();
        ulong idMask = bus.AwId is null ? 0UL : (bus.AwId.Width >= 64 ? ulong.MaxValue : (1UL << bus.AwId.Width) - 1UL);
        ulong id = options.Id.HasValue ? (options.Id.Value & idMask) : ((nextAutoId++) & idMask);

        if (data.IsEmpty)
            return Task.FromResult(new AxiWideWriteResult(address, 0, AxiResponse.Okay, id));

        var splits = AxiBurstSplitter.SplitWrite(address, data.Span, id, options, busBytes, version);
        var tcs = new TaskCompletionSource<AxiWideWriteResult>(TaskCreationOptions.None);
        int remaining = splits.Count;
        AxiResponse aggregate = AxiResponse.Okay;
        activeOps++;

        if (!bWaitersById.TryGetValue(id, out var bq))
            bWaitersById[id] = bq = new Queue<Action<AxiResponse>>();

        foreach (var seg in splits)
        {
            checker?.CheckAddressPhase("AW", seg.Address, seg.BeatCount, seg.SizeLog2, seg.Burst, busBytes);
            awQueue.Enqueue(seg);
            foreach (var beat in seg.WriteBeats!)
                wQueue.Enqueue((id, beat));
            bq.Enqueue(resp =>
            {
                if ((byte)resp > (byte)aggregate) aggregate = resp;
                if (--remaining == 0)
                {
                    activeOps--;
                    NotifyIdleIfDone();
                    tcs.TrySetResult(new AxiWideWriteResult(address, data.Length, aggregate, id));
                }
            });
        }

        if (ct.CanBeCanceled)
        {
            var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            _ = tcs.Task.ContinueWith(_ => reg.Dispose(), TaskScheduler.Default);
        }
        return tcs.Task;
    }

    /// <summary>Writes <paramref name="data"/> starting at <paramref name="address"/> and awaits completion.</summary>
    public Task<AxiWideWriteResult> WriteAsync(
        ulong address,
        ReadOnlyMemory<byte> data,
        AxiBurstOptions? options = null,
        CancellationToken ct = default)
        => InitWrite(address, data, options, ct);

    /// <summary>Waits until all pending write operations have completed.</summary>
    public Task WaitIdleAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (Idle) return Task.CompletedTask;
        var tcs = new TaskCompletionSource(TaskCreationOptions.None);
        idleWaiters.Add(tcs);
        if (ct.CanBeCanceled)
        {
            var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            _ = tcs.Task.ContinueWith(_ => reg.Dispose(), TaskScheduler.Default);
        }
        return tcs.Task;
    }

    void EnsureStarted()
    {
        if (started) return;
        started = true;
        var token = internalCts.Token;
        awTask = AwLoopAsync(token);
        wTask = WLoopAsync(token);
        bTask = BLoopAsync(token);
    }

    async Task AwLoopAsync(CancellationToken ct)
    {
        ulong cycle = 0;
        bool driving = false;
        while (!ct.IsCancellationRequested)
        {
            if (bus.IsInReset)
            {
                bus.AwValid.Write(false);
                driving = false;
                await bus.Clock.RisingEdgeAsync(ct);
                continue;
            }
            if (!driving && awQueue.Count > 0 && !AwPause.ShouldPause(cycle))
            {
                var seg = awQueue.Peek();
                bus.AwId?.WriteUInt64(seg.Id);
                bus.AwAddr.WriteUInt64(seg.Address);
                bus.AwLen.WriteUInt64((ulong)(seg.BeatCount - 1));
                bus.AwSize.WriteUInt64((ulong)seg.SizeLog2);
                bus.AwBurst.WriteUInt64((ulong)seg.Burst);
                bus.AwLock?.WriteUInt64(seg.Lock);
                bus.AwCache?.WriteUInt64(seg.Cache);
                bus.AwProt?.WriteUInt64(seg.Prot);
                bus.AwQos?.WriteUInt64(seg.Qos);
                bus.AwRegion?.WriteUInt64(seg.Region);
                bus.AwUser?.WriteBigInt(seg.User);
                bus.AwValid.Write(true);
                driving = true;
            }
            cycle++;
            await bus.Clock.RisingEdgeAsync(ct);
            if (driving && bus.AwReady.Read())
            {
                awQueue.Dequeue();
                driving = false;
                if (awQueue.Count > 0 && !AwPause.ShouldPause(cycle))
                {
                    var next = awQueue.Peek();
                    bus.AwId?.WriteUInt64(next.Id);
                    bus.AwAddr.WriteUInt64(next.Address);
                    bus.AwLen.WriteUInt64((ulong)(next.BeatCount - 1));
                    bus.AwSize.WriteUInt64((ulong)next.SizeLog2);
                    bus.AwBurst.WriteUInt64((ulong)next.Burst);
                    bus.AwLock?.WriteUInt64(next.Lock);
                    bus.AwCache?.WriteUInt64(next.Cache);
                    bus.AwProt?.WriteUInt64(next.Prot);
                    bus.AwQos?.WriteUInt64(next.Qos);
                    bus.AwRegion?.WriteUInt64(next.Region);
                    bus.AwUser?.WriteBigInt(next.User);
                    bus.AwValid.Write(true);
                    driving = true;
                }
                else
                {
                    bus.AwValid.Write(false);
                }
            }
        }
    }

    async Task WLoopAsync(CancellationToken ct)
    {
        ulong cycle = 0;
        bool driving = false;
        while (!ct.IsCancellationRequested)
        {
            if (bus.IsInReset)
            {
                bus.WValid.Write(false);
                bus.WLast.Write(false);
                driving = false;
                await bus.Clock.RisingEdgeAsync(ct);
                continue;
            }
            if (!driving && wQueue.Count > 0 && !WPause.ShouldPause(cycle))
            {
                var (id, beat) = wQueue.Peek();
                bus.WId?.WriteUInt64(id);
                bus.WData.WriteBigInt(beat.Data);
                bus.WStrb.WriteBigInt(beat.Strobe);
                bus.WLast.Write(beat.Last);
                bus.WValid.Write(true);
                driving = true;
            }
            cycle++;
            await bus.Clock.RisingEdgeAsync(ct);
            if (driving && bus.WReady.Read())
            {
                wQueue.Dequeue();
                driving = false;
                if (wQueue.Count > 0 && !WPause.ShouldPause(cycle))
                {
                    var (nextId, nextBeat) = wQueue.Peek();
                    bus.WId?.WriteUInt64(nextId);
                    bus.WData.WriteBigInt(nextBeat.Data);
                    bus.WStrb.WriteBigInt(nextBeat.Strobe);
                    bus.WLast.Write(nextBeat.Last);
                    bus.WValid.Write(true);
                    driving = true;
                }
                else
                {
                    bus.WValid.Write(false);
                    bus.WLast.Write(false);
                }
            }
        }
    }

    async Task BLoopAsync(CancellationToken ct)
    {
        ulong cycle = 0;
        while (!ct.IsCancellationRequested)
        {
            if (bus.IsInReset)
            {
                bus.BReady.Write(false);
                await bus.Clock.RisingEdgeAsync(ct);
                continue;
            }
            bool ready = !BPause.ShouldPause(cycle++);
            bus.BReady.Write(ready);
            await bus.Clock.RisingEdgeAsync(ct);
            if (ready && bus.BValid.Read())
            {
                ulong bid = bus.BId?.ReadUInt64() ?? 0UL;
                var resp = (AxiResponse)(byte)bus.BResp.ReadUInt64();
                if (bWaitersById.TryGetValue(bid, out var q) && q.Count > 0)
                {
                    var cb = q.Dequeue();
                    if (q.Count == 0) bWaitersById.Remove(bid);
                    cb(resp);
                }
            }
        }
    }

    void NotifyIdleIfDone()
    {
        if (!Idle || idleWaiters.Count == 0) return;
        var arr = idleWaiters.ToArray();
        idleWaiters.Clear();
        foreach (var w in arr) w.TrySetResult();
    }

    /// <summary>Stops background channel tasks.</summary>
    public void Dispose()
    {
        internalCts.Cancel();
        internalCts.Dispose();
    }
}

/// <summary>Pipelined, arbitrary-width AXI4/AXI3 read master driving AR and R channels concurrently with automatic burst splitting.</summary>
public sealed class AxiReadMaster : IDisposable
{
    readonly AxiWideBus bus;
    readonly AxiProtocolVersion version;
    readonly Axi4ProtocolChecker? checker;
    readonly int busBytes;

    readonly Queue<AxiBurstSplitter.BurstSegment> arQueue = new();
    readonly Dictionary<ulong, Queue<PendingReadBurst>> rWaitersById = [];
    readonly List<TaskCompletionSource> idleWaiters = [];

    ulong nextAutoId;
    int activeOps;
    bool started;
    readonly CancellationTokenSource internalCts = new();
    Task? arTask, rTask;

    sealed class PendingReadBurst(
        AxiBurstSplitter.BurstSegment seg,
        byte[] dst,
        List<AxiResponse> resps,
        Action onComplete)
    {
        public readonly AxiBurstSplitter.BurstSegment Segment = seg;
        public readonly byte[] Destination = dst;
        public readonly List<AxiResponse> Responses = resps;
        public readonly Action OnComplete = onComplete;
        public int BeatIndex;
        public int DstOffset = seg.DataOffset;
        public int BytesRemaining = seg.ByteLength;
    }

    /// <summary>Creates a pipelined AXI read master bound to <paramref name="bus"/>.</summary>
    public AxiReadMaster(
        AxiWideBus bus,
        AxiProtocolVersion version = AxiProtocolVersion.Axi4,
        Axi4ProtocolChecker? checker = null)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        this.version = version;
        this.checker = checker;
        busBytes = bus.BusBytes;
        this.bus.ArValid.Write(false);
        this.bus.RReady.Write(false);
    }

    /// <summary>Pause generator inserted on the AR channel (<c>ARVALID</c>).</summary>
    public PauseGenerator ArPause { get; set; } = PauseGenerator.Never;

    /// <summary>Pause generator inserted on the R channel (<c>RREADY</c> backpressure).</summary>
    public PauseGenerator RPause { get; set; } = PauseGenerator.Never;

    /// <summary>True when no read transactions are pending or in flight.</summary>
    public bool Idle => activeOps == 0 && arQueue.Count == 0;

    /// <summary>Initiates a pipelined non-blocking read operation returning a task that completes when all split bursts finish.</summary>
    public Task<AxiWideReadResult> InitRead(
        ulong address,
        int length,
        AxiBurstOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ct.ThrowIfCancellationRequested();
        EnsureStarted();
        options ??= new AxiBurstOptions();
        ulong idMask = bus.ArId is null ? 0UL : (bus.ArId.Width >= 64 ? ulong.MaxValue : (1UL << bus.ArId.Width) - 1UL);
        ulong id = options.Id.HasValue ? (options.Id.Value & idMask) : ((nextAutoId++) & idMask);

        if (length == 0)
            return Task.FromResult(new AxiWideReadResult(address, [], [], id));

        var splits = AxiBurstSplitter.SplitRead(address, length, id, options, busBytes, version);
        var buffer = new byte[length];
        var resps = new List<AxiResponse>();
        var tcs = new TaskCompletionSource<AxiWideReadResult>(TaskCreationOptions.None);
        int remaining = splits.Count;
        activeOps++;

        if (!rWaitersById.TryGetValue(id, out var rq))
            rWaitersById[id] = rq = new Queue<PendingReadBurst>();

        foreach (var seg in splits)
        {
            checker?.CheckAddressPhase("AR", seg.Address, seg.BeatCount, seg.SizeLog2, seg.Burst, busBytes);
            arQueue.Enqueue(seg);
            rq.Enqueue(new PendingReadBurst(seg, buffer, resps, () =>
            {
                if (--remaining == 0)
                {
                    activeOps--;
                    NotifyIdleIfDone();
                    tcs.TrySetResult(new AxiWideReadResult(address, buffer, resps, id));
                }
            }));
        }

        if (ct.CanBeCanceled)
        {
            var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            _ = tcs.Task.ContinueWith(_ => reg.Dispose(), TaskScheduler.Default);
        }
        return tcs.Task;
    }

    /// <summary>Reads <paramref name="length"/> bytes starting at <paramref name="address"/>.</summary>
    public Task<AxiWideReadResult> ReadBurstBytesAsync(
        ulong address,
        int length,
        AxiBurstOptions? options = null,
        CancellationToken ct = default)
        => InitRead(address, length, options, ct);

    /// <summary>Waits until all pending read operations have completed.</summary>
    public Task WaitIdleAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (Idle) return Task.CompletedTask;
        var tcs = new TaskCompletionSource(TaskCreationOptions.None);
        idleWaiters.Add(tcs);
        if (ct.CanBeCanceled)
        {
            var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            _ = tcs.Task.ContinueWith(_ => reg.Dispose(), TaskScheduler.Default);
        }
        return tcs.Task;
    }

    void EnsureStarted()
    {
        if (started) return;
        started = true;
        var token = internalCts.Token;
        arTask = ArLoopAsync(token);
        rTask = RLoopAsync(token);
    }

    async Task ArLoopAsync(CancellationToken ct)
    {
        ulong cycle = 0;
        bool driving = false;
        while (!ct.IsCancellationRequested)
        {
            if (bus.IsInReset)
            {
                bus.ArValid.Write(false);
                driving = false;
                await bus.Clock.RisingEdgeAsync(ct);
                continue;
            }
            if (!driving && arQueue.Count > 0 && !ArPause.ShouldPause(cycle))
            {
                var seg = arQueue.Peek();
                bus.ArId?.WriteUInt64(seg.Id);
                bus.ArAddr.WriteUInt64(seg.Address);
                bus.ArLen.WriteUInt64((ulong)(seg.BeatCount - 1));
                bus.ArSize.WriteUInt64((ulong)seg.SizeLog2);
                bus.ArBurst.WriteUInt64((ulong)seg.Burst);
                bus.ArLock?.WriteUInt64(seg.Lock);
                bus.ArCache?.WriteUInt64(seg.Cache);
                bus.ArProt?.WriteUInt64(seg.Prot);
                bus.ArQos?.WriteUInt64(seg.Qos);
                bus.ArRegion?.WriteUInt64(seg.Region);
                bus.ArUser?.WriteBigInt(seg.User);
                bus.ArValid.Write(true);
                driving = true;
            }
            cycle++;
            await bus.Clock.RisingEdgeAsync(ct);
            if (driving && bus.ArReady.Read())
            {
                arQueue.Dequeue();
                driving = false;
                if (arQueue.Count > 0 && !ArPause.ShouldPause(cycle))
                {
                    var next = arQueue.Peek();
                    bus.ArId?.WriteUInt64(next.Id);
                    bus.ArAddr.WriteUInt64(next.Address);
                    bus.ArLen.WriteUInt64((ulong)(next.BeatCount - 1));
                    bus.ArSize.WriteUInt64((ulong)next.SizeLog2);
                    bus.ArBurst.WriteUInt64((ulong)next.Burst);
                    bus.ArLock?.WriteUInt64(next.Lock);
                    bus.ArCache?.WriteUInt64(next.Cache);
                    bus.ArProt?.WriteUInt64(next.Prot);
                    bus.ArQos?.WriteUInt64(next.Qos);
                    bus.ArRegion?.WriteUInt64(next.Region);
                    bus.ArUser?.WriteBigInt(next.User);
                    bus.ArValid.Write(true);
                    driving = true;
                }
                else
                {
                    bus.ArValid.Write(false);
                }
            }
        }
    }

    async Task RLoopAsync(CancellationToken ct)
    {
        ulong cycle = 0;
        byte[] beatScratch = new byte[busBytes];
        while (!ct.IsCancellationRequested)
        {
            if (bus.IsInReset)
            {
                bus.RReady.Write(false);
                await bus.Clock.RisingEdgeAsync(ct);
                continue;
            }
            bool ready = !RPause.ShouldPause(cycle++);
            bus.RReady.Write(ready);
            await bus.Clock.RisingEdgeAsync(ct);
            if (ready && bus.RValid.Read())
            {
                ulong rid = bus.RId?.ReadUInt64() ?? 0UL;
                var rresp = (AxiResponse)(byte)bus.RResp.ReadUInt64();
                bool rlast = bus.RLast.Read();
                bus.RData.ReadBytes(beatScratch);

                if (rWaitersById.TryGetValue(rid, out var q) && q.Count > 0)
                {
                    var pending = q.Peek();
                    var seg = pending.Segment;
                    int beatBytes = 1 << seg.SizeLog2;
                    ulong beatAddr = Axi4Addressing.ComputeBeatAddress(seg.Address, pending.BeatIndex, seg.BeatCount, seg.SizeLog2, seg.Burst);
                    ulong beatAligned = (beatAddr / (ulong)beatBytes) * (ulong)beatBytes;
                    ulong busBase = (beatAddr / (ulong)busBytes) * (ulong)busBytes;
                    int startLane = (int)(beatAddr - busBase);
                    int endLane = (int)((beatAligned + (ulong)beatBytes) - busBase);
                    int take = Math.Min(pending.BytesRemaining, endLane - startLane);
                    if (take > 0)
                    {
                        beatScratch.AsSpan(startLane, take).CopyTo(pending.Destination.AsSpan(pending.DstOffset, take));
                        pending.DstOffset += take;
                        pending.BytesRemaining -= take;
                    }
                    pending.Responses.Add(rresp);
                    pending.BeatIndex++;
                    if (rlast || pending.BeatIndex >= seg.BeatCount)
                    {
                        q.Dequeue();
                        if (q.Count == 0) rWaitersById.Remove(rid);
                        pending.OnComplete();
                    }
                }
            }
        }
    }

    void NotifyIdleIfDone()
    {
        if (!Idle || idleWaiters.Count == 0) return;
        var arr = idleWaiters.ToArray();
        idleWaiters.Clear();
        foreach (var w in arr) w.TrySetResult();
    }

    /// <summary>Stops background channel tasks.</summary>
    public void Dispose()
    {
        internalCts.Cancel();
        internalCts.Dispose();
    }
}

/// <summary>Full-duplex arbitrary-width pipelined AXI4/AXI3 master implementing <see cref="IMemoryInterface"/> (matching <c>cocotbext.axi.AxiMaster</c>).</summary>
public sealed class AxiFullMaster : MemoryInterfaceBase, IDisposable
{
    readonly AxiWideBus bus;

    /// <summary>Underlying write channel master.</summary>
    public AxiWriteMaster WriteIf { get; }

    /// <summary>Underlying read channel master.</summary>
    public AxiReadMaster ReadIf { get; }

    /// <summary>Creates a full AXI4/AXI3 master bound to <paramref name="bus"/>.</summary>
    public AxiFullMaster(
        AxiWideBus bus,
        AxiProtocolVersion version = AxiProtocolVersion.Axi4,
        Axi4ProtocolChecker? checker = null)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        WriteIf = new AxiWriteMaster(bus, version, checker);
        ReadIf = new AxiReadMaster(bus, version, checker);
    }

    /// <inheritdoc />
    public override ulong Size => bus.AwAddr.Width >= 64 ? ulong.MaxValue : (1UL << bus.AwAddr.Width);

    /// <summary>True when both read and write channels are idle.</summary>
    public bool Idle => WriteIf.Idle && ReadIf.Idle;

    /// <summary>Initiates a non-blocking pipelined write operation.</summary>
    public Task<AxiWideWriteResult> InitWrite(ulong address, ReadOnlyMemory<byte> data, AxiBurstOptions? options = null, CancellationToken ct = default)
        => WriteIf.InitWrite(address, data, options, ct);

    /// <summary>Initiates a non-blocking pipelined read operation.</summary>
    public Task<AxiWideReadResult> InitRead(ulong address, int length, AxiBurstOptions? options = null, CancellationToken ct = default)
        => ReadIf.InitRead(address, length, options, ct);

    /// <inheritdoc />
    public override async Task<byte[]> ReadAsync(ulong address, int length, CancellationToken ct = default)
        => (await ReadIf.InitRead(address, length, null, ct)).Data;

    /// <inheritdoc />
    public override Task WriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
        => WriteIf.InitWrite(address, data, null, ct);

    /// <summary>Reads bytes using explicit burst options.</summary>
    public Task<AxiWideReadResult> ReadWithOptionsAsync(ulong address, int length, AxiBurstOptions options, CancellationToken ct = default)
        => ReadIf.InitRead(address, length, options, ct);

    /// <summary>Writes bytes using explicit burst options.</summary>
    public Task<AxiWideWriteResult> WriteWithOptionsAsync(ulong address, ReadOnlyMemory<byte> data, AxiBurstOptions options, CancellationToken ct = default)
        => WriteIf.InitWrite(address, data, options, ct);

    /// <summary>Waits until both write and read channels are idle.</summary>
    public async Task WaitIdleAsync(CancellationToken ct = default)
    {
        await WriteIf.WaitIdleAsync(ct);
        await ReadIf.WaitIdleAsync(ct);
    }

    /// <summary>Stops both read and write channel drivers.</summary>
    public void Dispose()
    {
        WriteIf.Dispose();
        ReadIf.Dispose();
    }
}

/// <summary>Write-channel AXI4/AXI3 slave handling arbitrary W/AW arrival ordering and customizable backing targets.</summary>
public class AxiWriteSlave
{
    readonly AxiWideBus bus;
    readonly Axi4ProtocolChecker? checker;
    readonly int busBytes;

    sealed record AwPacket(ulong Id, ulong Addr, int Beats, int SizeLog2, Axi4BurstType Burst);
    sealed record WBeat(byte[] Data, byte[] Strobe, bool Last);

    /// <summary>Backing memory or address-space target for write operations.</summary>
    public Region Target { get; set; }

    /// <summary>Pause generator inserted on <c>AWREADY</c>.</summary>
    public PauseGenerator AwPause { get; set; } = PauseGenerator.Never;

    /// <summary>Pause generator inserted on <c>WREADY</c>.</summary>
    public PauseGenerator WPause { get; set; } = PauseGenerator.Never;

    /// <summary>Pause generator inserted on <c>BVALID</c>.</summary>
    public PauseGenerator BPause { get; set; } = PauseGenerator.Never;

    /// <summary>Optional error injection callback receiving <c>(address, length)</c> and returning an <see cref="AxiResponse"/>.</summary>
    public Func<ulong, int, AxiResponse>? ErrorInjector { get; set; }

    /// <summary>Creates an AXI write slave bound to <paramref name="bus"/> and <paramref name="target"/>.</summary>
    public AxiWriteSlave(AxiWideBus bus, Region? target = null, Axi4ProtocolChecker? checker = null)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        this.checker = checker;
        busBytes = bus.BusBytes;
        Target = target ?? new SparseMemoryRegion();
        this.bus.AwReady.Write(false);
        this.bus.WReady.Write(false);
        this.bus.BValid.Write(false);
    }

    /// <summary>Handles an assembled write burst against <see cref="Target"/> (override for custom peripheral behavior).</summary>
    protected virtual async Task<AxiResponse> HandleWriteBurstAsync(
        ulong address,
        IReadOnlyList<(ulong BusBase, byte[] Data, byte[] Strobe)> beats,
        CancellationToken ct)
    {
        foreach (var (busBase, data, strb) in beats)
        {
            if (ErrorInjector is not null)
            {
                var injected = ErrorInjector(busBase, busBytes);
                if (injected != AxiResponse.Okay) return injected;
            }
            for (int lane = 0; lane < busBytes; lane++)
            {
                if (((strb[lane >> 3] >> (lane & 7)) & 1) != 0)
                    await Target.WriteAsync(busBase + (ulong)lane, new[] { data[lane] }, ct);
            }
        }
        return AxiResponse.Okay;
    }

    /// <summary>Serves AW, W, and B channels concurrently until <paramref name="ct"/> is cancelled.</summary>
    public async Task ServeAsync(CancellationToken ct)
    {
        var awQueue = new Queue<AwPacket>();
        var wBurstQueue = new Queue<List<WBeat>>();
        var bQueue = new Queue<(ulong Id, AxiResponse Resp)>();
        var currentW = new List<WBeat>();
        bool processingPair = false;

        async Task ProcessPendingAsync()
        {
            if (processingPair) return;
            processingPair = true;
            try
            {
                while (awQueue.Count > 0 && wBurstQueue.Count > 0)
                {
                    var aw = awQueue.Dequeue();
                    var wBeats = wBurstQueue.Dequeue();
                    checker?.CheckWriteLast(wBeats.Count, aw.Beats);
                    var mapped = new List<(ulong, byte[], byte[])>(wBeats.Count);
                    for (int i = 0; i < wBeats.Count; i++)
                    {
                        ulong beatAddr = Axi4Addressing.ComputeBeatAddress(aw.Addr, i, aw.Beats, aw.SizeLog2, aw.Burst);
                        ulong busBase = (beatAddr / (ulong)busBytes) * (ulong)busBytes;
                        mapped.Add((busBase, wBeats[i].Data, wBeats[i].Strobe));
                    }
                    AxiResponse resp = await HandleWriteBurstAsync(aw.Addr, mapped, ct);
                    bQueue.Enqueue((aw.Id, resp));
                }
            }
            finally
            {
                processingPair = false;
            }
        }

        Task AwTask() => RunAwAsync(ct);
        async Task RunAwAsync(CancellationToken token)
        {
            ulong cycle = 0;
            while (!token.IsCancellationRequested)
            {
                if (bus.IsInReset)
                {
                    bus.AwReady.Write(false);
                    awQueue.Clear();
                    await bus.Clock.RisingEdgeAsync(token);
                    continue;
                }
                bool ready = !AwPause.ShouldPause(cycle++);
                bus.AwReady.Write(ready);
                await bus.Clock.RisingEdgeAsync(token);
                if (ready && bus.AwValid.Read())
                {
                    ulong id = bus.AwId?.ReadUInt64() ?? 0UL;
                    ulong addr = bus.AwAddr.ReadUInt64();
                    int beats = (int)bus.AwLen.ReadUInt64() + 1;
                    int sizeLog2 = (int)bus.AwSize.ReadUInt64();
                    var burst = (Axi4BurstType)(byte)bus.AwBurst.ReadUInt64();
                    checker?.CheckAddressPhase("AW", addr, beats, sizeLog2, burst, busBytes);
                    awQueue.Enqueue(new AwPacket(id, addr, beats, sizeLog2, burst));
                    await ProcessPendingAsync();
                }
            }
        }

        Task WTask() => RunWAsync(ct);
        async Task RunWAsync(CancellationToken token)
        {
            ulong cycle = 0;
            int strbBytes = (busBytes + 7) / 8;
            while (!token.IsCancellationRequested)
            {
                if (bus.IsInReset)
                {
                    bus.WReady.Write(false);
                    currentW.Clear();
                    wBurstQueue.Clear();
                    await bus.Clock.RisingEdgeAsync(token);
                    continue;
                }
                bool ready = !WPause.ShouldPause(cycle++);
                bus.WReady.Write(ready);
                await bus.Clock.RisingEdgeAsync(token);
                if (ready && bus.WValid.Read())
                {
                    byte[] data = new byte[busBytes];
                    byte[] strb = new byte[strbBytes];
                    bus.WData.ReadBytes(data);
                    bus.WStrb.ReadBytes(strb);
                    bool last = bus.WLast.Read();
                    currentW.Add(new WBeat(data, strb, last));
                    if (last)
                    {
                        wBurstQueue.Enqueue(currentW);
                        currentW = [];
                        await ProcessPendingAsync();
                    }
                }
            }
        }

        Task BTask() => RunBAsync(ct);
        async Task RunBAsync(CancellationToken token)
        {
            ulong cycle = 0;
            bool driving = false;
            while (!token.IsCancellationRequested)
            {
                if (bus.IsInReset)
                {
                    bus.BValid.Write(false);
                    bQueue.Clear();
                    driving = false;
                    await bus.Clock.RisingEdgeAsync(token);
                    continue;
                }
                if (!driving && bQueue.Count > 0 && !BPause.ShouldPause(cycle))
                {
                    var (bid, resp) = bQueue.Peek();
                    bus.BId?.WriteUInt64(bid);
                    bus.BResp.WriteUInt64((ulong)resp);
                    bus.BValid.Write(true);
                    driving = true;
                }
                cycle++;
                await bus.Clock.RisingEdgeAsync(token);
                if (driving && bus.BReady.Read())
                {
                    bQueue.Dequeue();
                    driving = false;
                    if (bQueue.Count > 0 && !BPause.ShouldPause(cycle))
                    {
                        var (nextId, nextResp) = bQueue.Peek();
                        bus.BId?.WriteUInt64(nextId);
                        bus.BResp.WriteUInt64((ulong)nextResp);
                        bus.BValid.Write(true);
                        driving = true;
                    }
                    else
                    {
                        bus.BValid.Write(false);
                    }
                }
            }
        }

        await Task.WhenAll(AwTask(), WTask(), BTask());
    }
}

/// <summary>Read-channel AXI4/AXI3 slave handling pipelined bursts and customizable backing targets.</summary>
public class AxiReadSlave
{
    readonly AxiWideBus bus;
    readonly Axi4ProtocolChecker? checker;
    readonly int busBytes;

    sealed record RBeat(ulong Id, byte[] Data, AxiResponse Resp, bool Last);

    /// <summary>Backing memory or address-space target for read operations.</summary>
    public Region Target { get; set; }

    /// <summary>Pause generator inserted on <c>ARREADY</c>.</summary>
    public PauseGenerator ArPause { get; set; } = PauseGenerator.Never;

    /// <summary>Pause generator inserted on <c>RVALID</c>.</summary>
    public PauseGenerator RPause { get; set; } = PauseGenerator.Never;

    /// <summary>Optional error injection callback receiving <c>(address, length)</c> and returning an <see cref="AxiResponse"/>.</summary>
    public Func<ulong, int, AxiResponse>? ErrorInjector { get; set; }

    /// <summary>Creates an AXI read slave bound to <paramref name="bus"/> and <paramref name="target"/>.</summary>
    public AxiReadSlave(AxiWideBus bus, Region? target = null, Axi4ProtocolChecker? checker = null)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        this.checker = checker;
        busBytes = bus.BusBytes;
        Target = target ?? new SparseMemoryRegion();
        this.bus.ArReady.Write(false);
        this.bus.RValid.Write(false);
        this.bus.RLast.Write(false);
    }

    /// <summary>Reads one bus-width word from <see cref="Target"/> (override for custom peripheral behavior).</summary>
    protected virtual async Task<(byte[] Data, AxiResponse Response)> HandleReadBeatAsync(ulong busBase, CancellationToken ct)
    {
        if (ErrorInjector is not null)
        {
            var injected = ErrorInjector(busBase, busBytes);
            if (injected != AxiResponse.Okay) return (new byte[busBytes], injected);
        }
        byte[] word = await Target.ReadAsync(busBase, busBytes, ct);
        return (word, AxiResponse.Okay);
    }

    /// <summary>Serves AR and R channels concurrently until <paramref name="ct"/> is cancelled.</summary>
    public async Task ServeAsync(CancellationToken ct)
    {
        var rQueue = new Queue<RBeat>();

        async Task RunArAsync()
        {
            ulong cycle = 0;
            while (!ct.IsCancellationRequested)
            {
                if (bus.IsInReset)
                {
                    bus.ArReady.Write(false);
                    rQueue.Clear();
                    await bus.Clock.RisingEdgeAsync(ct);
                    continue;
                }
                bool ready = !ArPause.ShouldPause(cycle++);
                bus.ArReady.Write(ready);
                await bus.Clock.RisingEdgeAsync(ct);
                if (ready && bus.ArValid.Read())
                {
                    ulong id = bus.ArId?.ReadUInt64() ?? 0UL;
                    ulong addr = bus.ArAddr.ReadUInt64();
                    int beats = (int)bus.ArLen.ReadUInt64() + 1;
                    int sizeLog2 = (int)bus.ArSize.ReadUInt64();
                    var burst = (Axi4BurstType)(byte)bus.ArBurst.ReadUInt64();
                    checker?.CheckAddressPhase("AR", addr, beats, sizeLog2, burst, busBytes);
                    for (int i = 0; i < beats; i++)
                    {
                        ulong beatAddr = Axi4Addressing.ComputeBeatAddress(addr, i, beats, sizeLog2, burst);
                        ulong busBase = (beatAddr / (ulong)busBytes) * (ulong)busBytes;
                        var (data, resp) = await HandleReadBeatAsync(busBase, ct);
                        rQueue.Enqueue(new RBeat(id, data, resp, i == beats - 1));
                    }
                }
            }
        }

        async Task RunRAsync()
        {
            ulong cycle = 0;
            bool driving = false;
            while (!ct.IsCancellationRequested)
            {
                if (bus.IsInReset)
                {
                    bus.RValid.Write(false);
                    bus.RLast.Write(false);
                    driving = false;
                    await bus.Clock.RisingEdgeAsync(ct);
                    continue;
                }
                if (!driving && rQueue.Count > 0 && !RPause.ShouldPause(cycle))
                {
                    var beat = rQueue.Peek();
                    bus.RId?.WriteUInt64(beat.Id);
                    bus.RData.WriteBytes(beat.Data);
                    bus.RResp.WriteUInt64((ulong)beat.Resp);
                    bus.RLast.Write(beat.Last);
                    bus.RValid.Write(true);
                    driving = true;
                }
                cycle++;
                await bus.Clock.RisingEdgeAsync(ct);
                if (driving && bus.RReady.Read())
                {
                    rQueue.Dequeue();
                    driving = false;
                    if (rQueue.Count > 0 && !RPause.ShouldPause(cycle))
                    {
                        var next = rQueue.Peek();
                        bus.RId?.WriteUInt64(next.Id);
                        bus.RData.WriteBytes(next.Data);
                        bus.RResp.WriteUInt64((ulong)next.Resp);
                        bus.RLast.Write(next.Last);
                        bus.RValid.Write(true);
                        driving = true;
                    }
                    else
                    {
                        bus.RValid.Write(false);
                        bus.RLast.Write(false);
                    }
                }
            }
        }

        await Task.WhenAll(RunArAsync(), RunRAsync());
    }
}

/// <summary>Full-duplex arbitrary-width AXI4/AXI3 slave delegating reads and writes to a <see cref="Region"/> or <see cref="AddressSpace"/>.</summary>
public class AxiFullSlave
{
    /// <summary>Write-channel slave handler.</summary>
    public AxiWriteSlave WriteIf { get; }

    /// <summary>Read-channel slave handler.</summary>
    public AxiReadSlave ReadIf { get; }

    /// <summary>Shared target region.</summary>
    public Region Target
    {
        get => WriteIf.Target;
        set { WriteIf.Target = value; ReadIf.Target = value; }
    }

    /// <summary>Creates a full AXI4/AXI3 slave bound to <paramref name="bus"/> and <paramref name="target"/>.</summary>
    public AxiFullSlave(AxiWideBus bus, Region? target = null, Axi4ProtocolChecker? checker = null)
    {
        var shared = target ?? new SparseMemoryRegion();
        WriteIf = new AxiWriteSlave(bus, shared, checker);
        ReadIf = new AxiReadSlave(bus, shared, checker);
    }

    /// <summary>Serves read and write channels concurrently until <paramref name="ct"/> is cancelled.</summary>
    public Task ServeAsync(CancellationToken ct)
        => Task.WhenAll(WriteIf.ServeAsync(ct), ReadIf.ServeAsync(ct));
}

/// <summary>AXI4/AXI3 RAM model wrapping <see cref="AxiFullSlave"/> with backdoor read/write, hex dump, and shared multi-port backing support.</summary>
public class AxiRam : AxiFullSlave
{
    /// <summary>Creates an AXI RAM with an optional shared backing <paramref name="memory"/> region.</summary>
    public AxiRam(AxiWideBus bus, Region? memory = null, Axi4ProtocolChecker? checker = null)
        : base(bus, memory ?? new SparseMemoryRegion(), checker) { }

    /// <summary>Creates an AXI RAM of <paramref name="size"/> bytes.</summary>
    public AxiRam(AxiWideBus bus, ulong size, Axi4ProtocolChecker? checker = null)
        : base(bus, new SparseMemoryRegion(size), checker) { }

    /// <summary>Backdoor read into the RAM backing store.</summary>
    public byte[] Read(ulong address, int length) => Target.ReadBytes(address, length);

    /// <summary>Backdoor write into the RAM backing store.</summary>
    public void Write(ulong address, ReadOnlySpan<byte> data) => Target.WriteBytes(address, data);

    /// <summary>Returns a formatted hex dump of <paramref name="length"/> bytes at <paramref name="address"/>.</summary>
    public string HexDump(ulong address, int length, string prefix = "RAM") => Target.HexDump(address, length, prefix);
}

/// <summary>Passive 5-channel AXI4/AXI3 bus monitor verifying handshake/burst rules and recording observed transactions.</summary>
public sealed class AxiMonitor
{
    readonly AxiWideBus bus;
    readonly List<AxiObservedTransaction> observed = [];

    /// <summary>Creates a passive AXI monitor on <paramref name="bus"/>.</summary>
    public AxiMonitor(AxiWideBus bus, Axi4ProtocolChecker? checker = null)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        Checker = checker ?? new Axi4ProtocolChecker();
    }

    /// <summary>Protocol compliance checker populated during monitoring.</summary>
    public Axi4ProtocolChecker Checker { get; }

    /// <summary>All completed write and read bursts observed on the bus.</summary>
    public IReadOnlyList<AxiObservedTransaction> ObservedTransactions => observed;

    /// <summary>Optional callback invoked whenever a write or read transaction completes.</summary>
    public event Action<AxiObservedTransaction>? TransactionObserved;

    sealed class MonitoredArBurst(ulong addr, int beatCount, ulong startTime)
    {
        public ulong Addr { get; } = addr;
        public int BeatCount { get; } = beatCount;
        public ulong StartTime { get; } = startTime;
        public List<byte[]> Beats { get; } = new List<byte[]>(beatCount);
        public AxiResponse WorstResp { get; set; } = AxiResponse.Okay;
    }

    /// <summary>Monitors the bus passively until <paramref name="ct"/> is cancelled.</summary>
    public async Task MonitorAsync(CancellationToken ct)
    {
        int busBytes = bus.BusBytes;
        var awPending = new Queue<(ulong Id, ulong Addr, int Beats, int SizeLog2, Axi4BurstType Burst, ulong StartTime)>();
        var wCollected = new Queue<(List<(byte[] Data, byte[] Strb)> Beats, ulong EndTime)>();
        var curW = new List<(byte[] Data, byte[] Strb)>();
        var bPending = new Queue<(ulong Id, ulong Addr, byte[] Data, ulong StartTime)>();
        var arById = new Dictionary<ulong, Queue<MonitoredArBurst>>();

        bool prevAwV = false, prevAwR = false;
        bool prevWV = false, prevWR = false;
        bool prevBV = false, prevBR = false;
        bool prevArV = false, prevArR = false;
        bool prevRV = false, prevRR = false;

        int strbBytes = (busBytes + 7) / 8;

        while (!ct.IsCancellationRequested)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (bus.IsInReset)
            {
                prevAwV = prevAwR = prevWV = prevWR = prevBV = prevBR = prevArV = prevArR = prevRV = prevRR = false;
                continue;
            }

            bool awV = bus.AwValid.Read(), awR = bus.AwReady.Read();
            bool wV = bus.WValid.Read(), wR = bus.WReady.Read();
            bool bV = bus.BValid.Read(), bR = bus.BReady.Read();
            bool arV = bus.ArValid.Read(), arR = bus.ArReady.Read();
            bool rV = bus.RValid.Read(), rR = bus.RReady.Read();

            Checker.CheckValidStability("AW", prevAwV, prevAwR, awV);
            Checker.CheckValidStability("W", prevWV, prevWR, wV);
            Checker.CheckValidStability("B", prevBV, prevBR, bV);
            Checker.CheckValidStability("AR", prevArV, prevArR, arV);
            Checker.CheckValidStability("R", prevRV, prevRR, rV);

            prevAwV = awV; prevAwR = awR;
            prevWV = wV; prevWR = wR;
            prevBV = bV; prevBR = bR;
            prevArV = arV; prevArR = arR;
            prevRV = rV; prevRR = rR;

            ulong now = bus.Clock.CurrentTimePs;

            if (awV && awR)
            {
                ulong id = bus.AwId?.ReadUInt64() ?? 0UL;
                ulong addr = bus.AwAddr.ReadUInt64();
                int beats = (int)bus.AwLen.ReadUInt64() + 1;
                int sz = (int)bus.AwSize.ReadUInt64();
                var burst = (Axi4BurstType)(byte)bus.AwBurst.ReadUInt64();
                Checker.CheckAddressPhase("AW", addr, beats, sz, burst, busBytes);
                awPending.Enqueue((id, addr, beats, sz, burst, now));
            }

            if (wV && wR)
            {
                byte[] d = new byte[busBytes];
                byte[] s = new byte[strbBytes];
                bus.WData.ReadBytes(d);
                bus.WStrb.ReadBytes(s);
                curW.Add((d, s));
                if (bus.WLast.Read())
                {
                    wCollected.Enqueue((curW, now));
                    curW = [];
                }
            }

            while (awPending.Count > 0 && wCollected.Count > 0)
            {
                var aw = awPending.Dequeue();
                var (wBeats, _) = wCollected.Dequeue();
                Checker.CheckWriteLast(wBeats.Count, aw.Beats);
                var payload = new List<byte>();
                for (int i = 0; i < wBeats.Count; i++)
                    payload.AddRange(wBeats[i].Data);
                bPending.Enqueue((aw.Id, aw.Addr, [.. payload], aw.StartTime));
            }

            if (bV && bR && bPending.Count > 0)
            {
                var resp = (AxiResponse)(byte)bus.BResp.ReadUInt64();
                var wr = bPending.Dequeue();
                var tx = new AxiObservedTransaction(true, wr.Id, wr.Addr, wr.Data, resp, wr.StartTime, now);
                observed.Add(tx);
                TransactionObserved?.Invoke(tx);
            }

            if (arV && arR)
            {
                ulong id = bus.ArId?.ReadUInt64() ?? 0UL;
                ulong addr = bus.ArAddr.ReadUInt64();
                int beats = (int)bus.ArLen.ReadUInt64() + 1;
                int sz = (int)bus.ArSize.ReadUInt64();
                var burst = (Axi4BurstType)(byte)bus.ArBurst.ReadUInt64();
                Checker.CheckAddressPhase("AR", addr, beats, sz, burst, busBytes);
                if (!arById.TryGetValue(id, out var q))
                    arById[id] = q = new();
                q.Enqueue(new MonitoredArBurst(addr, beats, now));
            }

            if (rV && rR)
            {
                ulong rid = bus.RId?.ReadUInt64() ?? 0UL;
                var resp = (AxiResponse)(byte)bus.RResp.ReadUInt64();
                bool last = bus.RLast.Read();
                if (arById.TryGetValue(rid, out var q) && q.Count > 0)
                {
                    var entry = q.Peek();
                    byte[] d = new byte[busBytes];
                    bus.RData.ReadBytes(d);
                    entry.Beats.Add(d);
                    if ((byte)resp > (byte)entry.WorstResp) entry.WorstResp = resp;
                    if (last || entry.Beats.Count >= entry.BeatCount)
                    {
                        q.Dequeue();
                        if (q.Count == 0) arById.Remove(rid);
                        var allBytes = new byte[entry.Beats.Count * busBytes];
                        for (int i = 0; i < entry.Beats.Count; i++)
                            entry.Beats[i].CopyTo(allBytes, i * busBytes);
                        var tx = new AxiObservedTransaction(false, rid, entry.Addr, allBytes, entry.WorstResp, entry.StartTime, now);
                        observed.Add(tx);
                        TransactionObserved?.Invoke(tx);
                    }
                }
            }
        }
    }
}
