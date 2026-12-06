using System.Numerics;

namespace SharpTestBench.Protocols;

/// <summary>Standard AMBA AXI 2-bit response encoding.</summary>
public enum AxiResponse : byte
{
    /// <summary>Normal access success (0b00).</summary>
    Okay = 0,
    /// <summary>Exclusive access okay (0b01).</summary>
    ExOkay = 1,
    /// <summary>Slave error (0b10).</summary>
    SlvErr = 2,
    /// <summary>Decode error (0b11).</summary>
    DecErr = 3
}

/// <summary>2-bit AXI response width (<c>BRESP</c> / <c>RRESP</c>).</summary>
public readonly struct AxiRespWidth : IWidth
{
    /// <inheritdoc />
    public static int Bits => 2;
}

/// <summary>Result of a single AXI4-Lite read transaction.</summary>
/// <typeparam name="TData">Compile-time read data width.</typeparam>
/// <param name="Data">Read payload.</param>
/// <param name="Response">AXI read response code.</param>
public readonly record struct AxiLiteReadResult<TData>(UInt<TData> Data, AxiResponse Response) where TData : struct, IWidth;

/// <summary>Pin bundle for an AMBA AXI4-Lite master interface.</summary>
/// <typeparam name="TAddr">Address width.</typeparam>
/// <typeparam name="TData">Data width.</typeparam>
/// <typeparam name="TStrb">Write-strobe width (typically <c>TData / 8</c>).</typeparam>
public sealed record AxiLitePins<TAddr, TData, TStrb>(
    IProtocolClock Clock,
    IBitPin AwValid, IBitPin AwReady, IVectorPin<TAddr> AwAddr,
    IBitPin WValid, IBitPin WReady, IVectorPin<TData> WData, IVectorPin<TStrb> WStrb,
    IBitPin BValid, IBitPin BReady, IVectorPin<AxiRespWidth> BResp,
    IBitPin ArValid, IBitPin ArReady, IVectorPin<TAddr> ArAddr,
    IBitPin RValid, IBitPin RReady, IVectorPin<TData> RData, IVectorPin<AxiRespWidth> RResp)
    where TAddr : struct, IWidth
    where TData : struct, IWidth
    where TStrb : struct, IWidth;

/// <summary>Typed AMBA AXI4-Lite master BFM with concurrent AW/W channel handshaking and response checking.</summary>
public sealed class AxiLiteMaster<TAddr, TData, TStrb>
    where TAddr : struct, IWidth
    where TData : struct, IWidth
    where TStrb : struct, IWidth
{
    readonly AxiLitePins<TAddr, TData, TStrb> pins;

    /// <summary>Create an AXI4-Lite master BFM bound to <paramref name="pins"/>.</summary>
    public AxiLiteMaster(AxiLitePins<TAddr, TData, TStrb> pins)
    {
        ArgumentNullException.ThrowIfNull(pins);
        this.pins = pins;
    }

    /// <summary>Execute an AXI4-Lite write transaction (presenting AW and W concurrently, then awaiting B).</summary>
    public async Task<AxiResponse> WriteAsync(UInt<TAddr> address, UInt<TData> data, UInt<TStrb>? strobe = null, CancellationToken cancellation = default)
    {
        UInt<TStrb> strb = strobe ?? new UInt<TStrb>((BigInteger.One << TStrb.Bits) - 1);
        pins.AwAddr.Write(address);
        pins.WData.Write(data);
        pins.WStrb.Write(strb);
        pins.AwValid.Write(true);
        pins.WValid.Write(true);

        bool awDone = false, wDone = false;
        while (!awDone || !wDone)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (!awDone && pins.AwReady.Read()) { awDone = true; pins.AwValid.Write(false); }
            if (!wDone && pins.WReady.Read()) { wDone = true; pins.WValid.Write(false); }
        }

        pins.BReady.Write(true);
        AxiResponse resp;
        while (true)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (pins.BValid.Read())
            {
                resp = (AxiResponse)(byte)pins.BResp.Read().Value;
                break;
            }
        }
        pins.BReady.Write(false);
        return resp;
    }

    /// <summary>Execute an AXI4-Lite read transaction (AR handshake followed by R channel response).</summary>
    public async Task<AxiLiteReadResult<TData>> ReadAsync(UInt<TAddr> address, CancellationToken cancellation = default)
    {
        pins.ArAddr.Write(address);
        pins.ArValid.Write(true);
        while (true)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (pins.ArReady.Read()) break;
        }
        pins.ArValid.Write(false);

        pins.RReady.Write(true);
        UInt<TData> data;
        AxiResponse resp;
        while (true)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (pins.RValid.Read())
            {
                data = pins.RData.Read();
                resp = (AxiResponse)(byte)pins.RResp.Read().Value;
                break;
            }
        }
        pins.RReady.Write(false);
        return new(data, resp);
    }
}

/// <summary>Arbitrary-width AMBA AXI4-Lite bus bundle with optional <c>AWPROT</c>/<c>ARPROT</c>, reset, and <c>FromPrefix</c> discovery.</summary>
public sealed class AxiLiteBus
{
    /// <summary>Shared AXI4-Lite clock.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Optional reset pin.</summary>
    public IBitPin? Reset { get; init; }
    /// <summary>True when <see cref="Reset"/> is active-high.</summary>
    public bool ResetActiveHigh { get; init; }

    /// <summary>Write address valid (<c>AWVALID</c>).</summary>
    public required IBitPin AwValid { get; init; }
    /// <summary>Write address ready (<c>AWREADY</c>).</summary>
    public required IBitPin AwReady { get; init; }
    /// <summary>Write address (<c>AWADDR</c>).</summary>
    public required IWideVectorPin AwAddr { get; init; }
    /// <summary>Optional write protection (<c>AWPROT</c>).</summary>
    public IWideVectorPin? AwProt { get; init; }

    /// <summary>Write data valid (<c>WVALID</c>).</summary>
    public required IBitPin WValid { get; init; }
    /// <summary>Write data ready (<c>WREADY</c>).</summary>
    public required IBitPin WReady { get; init; }
    /// <summary>Write data (<c>WDATA</c>).</summary>
    public required IWideVectorPin WData { get; init; }
    /// <summary>Write byte strobes (<c>WSTRB</c>).</summary>
    public required IWideVectorPin WStrb { get; init; }

    /// <summary>Write response valid (<c>BVALID</c>).</summary>
    public required IBitPin BValid { get; init; }
    /// <summary>Write response ready (<c>BREADY</c>).</summary>
    public required IBitPin BReady { get; init; }
    /// <summary>Write response (<c>BRESP</c>).</summary>
    public required IWideVectorPin BResp { get; init; }

    /// <summary>Read address valid (<c>ARVALID</c>).</summary>
    public required IBitPin ArValid { get; init; }
    /// <summary>Read address ready (<c>ARREADY</c>).</summary>
    public required IBitPin ArReady { get; init; }
    /// <summary>Read address (<c>ARADDR</c>).</summary>
    public required IWideVectorPin ArAddr { get; init; }
    /// <summary>Optional read protection (<c>ARPROT</c>).</summary>
    public IWideVectorPin? ArProt { get; init; }

    /// <summary>Read data valid (<c>RVALID</c>).</summary>
    public required IBitPin RValid { get; init; }
    /// <summary>Read data ready (<c>RREADY</c>).</summary>
    public required IBitPin RReady { get; init; }
    /// <summary>Read data (<c>RDATA</c>).</summary>
    public required IWideVectorPin RData { get; init; }
    /// <summary>Read response (<c>RRESP</c>).</summary>
    public required IWideVectorPin RResp { get; init; }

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

    /// <summary>Auto-wires an <see cref="AxiLiteBus"/> using <paramref name="resolver"/> and <paramref name="prefix"/>.</summary>
    public static AxiLiteBus FromPrefix(IPinResolver resolver, IProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(clock);
        IBitPin? rst = reset ?? resolver.OptionalBit(prefix, "aresetn", "rst_n", "reset_n", "rst", "reset");
        return new AxiLiteBus
        {
            Clock = clock,
            Reset = rst,
            ResetActiveHigh = resetActiveHigh,
            AwValid = resolver.RequireBit(prefix, "awvalid"),
            AwReady = resolver.RequireBit(prefix, "awready"),
            AwAddr = resolver.RequireWide(prefix, "awaddr"),
            AwProt = resolver.OptionalWide(prefix, "awprot"),
            WValid = resolver.RequireBit(prefix, "wvalid"),
            WReady = resolver.RequireBit(prefix, "wready"),
            WData = resolver.RequireWide(prefix, "wdata"),
            WStrb = resolver.RequireWide(prefix, "wstrb"),
            BValid = resolver.RequireBit(prefix, "bvalid"),
            BReady = resolver.RequireBit(prefix, "bready"),
            BResp = resolver.RequireWide(prefix, "bresp"),
            ArValid = resolver.RequireBit(prefix, "arvalid"),
            ArReady = resolver.RequireBit(prefix, "arready"),
            ArAddr = resolver.RequireWide(prefix, "araddr"),
            ArProt = resolver.OptionalWide(prefix, "arprot"),
            RValid = resolver.RequireBit(prefix, "rvalid"),
            RReady = resolver.RequireBit(prefix, "rready"),
            RData = resolver.RequireWide(prefix, "rdata"),
            RResp = resolver.RequireWide(prefix, "rresp")
        };
    }

    /// <summary>Auto-wires an <see cref="AxiLiteBus"/> from a live HDL <see cref="HdlObject"/> scope.</summary>
    public static AxiLiteBus FromPrefix(HdlObject scope, IProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
        => FromPrefix(new HdlPinResolver(scope), clock, prefix, reset, resetActiveHigh);

    /// <summary>Auto-wires an <see cref="AxiLiteBus"/> from a <see cref="DirectSimSession"/>.</summary>
    public static AxiLiteBus FromPrefix(DirectSimSession session, DirectProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
        => FromPrefix(new DirectPinResolver(session, clock), clock, prefix, reset, resetActiveHigh);
}

/// <summary>Result of a wide AXI4-Lite transaction.</summary>
/// <param name="Address">Byte address.</param>
/// <param name="Data">Transferred bytes.</param>
/// <param name="Response">Aggregate AXI response.</param>
public sealed record AxiLiteTransactionResult(ulong Address, byte[] Data, AxiResponse Response);

/// <summary>Observed AXI4-Lite transfer captured by <see cref="AxiLiteMonitor"/>.</summary>
public sealed record AxiLiteObservedTransaction(
    bool IsWrite,
    ulong Address,
    byte[] Data,
    ulong Strobe,
    AxiResponse Response,
    ulong SimTimePs);

/// <summary>Pipelined AXI4-Lite master implementing <see cref="IMemoryInterface"/> with multi-word splitting, unaligned strobes, and per-channel pauses.</summary>
public sealed class AxiLitePipelinedMaster : MemoryInterfaceBase, IDisposable
{
    readonly AxiLiteBus bus;
    readonly int busBytes;

    readonly Queue<(ulong Addr, byte Prot)> awQueue = new();
    readonly Queue<(BigInteger Data, BigInteger Strb)> wQueue = new();
    readonly Queue<Action<AxiResponse>> bWaiters = new();

    readonly Queue<(ulong Addr, byte Prot)> arQueue = new();
    readonly Queue<(int StartLane, int Count, byte[] Dst, int Offset, Action<AxiResponse> Done)> rWaiters = new();
    readonly List<TaskCompletionSource> idleWaiters = [];

    int activeOps;
    bool started;
    readonly CancellationTokenSource internalCts = new();
    Task? awTask, wTask, bTask, arTask, rTask;

    /// <summary>Creates a pipelined AXI4-Lite master bound to <paramref name="bus"/>.</summary>
    public AxiLitePipelinedMaster(AxiLiteBus bus)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        busBytes = bus.BusBytes;
        this.bus.AwValid.Write(false);
        this.bus.WValid.Write(false);
        this.bus.BReady.Write(false);
        this.bus.ArValid.Write(false);
        this.bus.RReady.Write(false);
    }

    /// <inheritdoc />
    public override ulong Size => bus.AwAddr.Width >= 64 ? ulong.MaxValue : (1UL << bus.AwAddr.Width);

    /// <summary>Pause generator for AW channel.</summary>
    public PauseGenerator AwPause { get; set; } = PauseGenerator.Never;
    /// <summary>Pause generator for W channel.</summary>
    public PauseGenerator WPause { get; set; } = PauseGenerator.Never;
    /// <summary>Pause generator for B channel.</summary>
    public PauseGenerator BPause { get; set; } = PauseGenerator.Never;
    /// <summary>Pause generator for AR channel.</summary>
    public PauseGenerator ArPause { get; set; } = PauseGenerator.Never;
    /// <summary>Pause generator for R channel.</summary>
    public PauseGenerator RPause { get; set; } = PauseGenerator.Never;

    /// <summary>True when no reads or writes are pending or in flight.</summary>
    public bool Idle => activeOps == 0 && awQueue.Count == 0 && wQueue.Count == 0 && arQueue.Count == 0;

    /// <summary>Initiates a non-blocking write split automatically across bus-aligned words.</summary>
    public Task<AxiLiteTransactionResult> InitWrite(ulong address, ReadOnlyMemory<byte> data, byte prot = 0, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        EnsureStarted();
        if (data.IsEmpty) return Task.FromResult(new AxiLiteTransactionResult(address, [], AxiResponse.Okay));

        var words = new List<(ulong Addr, BigInteger Data, BigInteger Strb)>();
        var span = data.Span;
        int pos = 0;
        ulong cur = address;
        while (pos < span.Length)
        {
            ulong aligned = (cur / (ulong)busBytes) * (ulong)busBytes;
            int laneStart = (int)(cur - aligned);
            BigInteger word = BigInteger.Zero;
            BigInteger strb = BigInteger.Zero;
            for (int lane = laneStart; lane < busBytes && pos < span.Length; lane++)
            {
                word |= new BigInteger(span[pos++]) << (lane * 8);
                strb |= BigInteger.One << lane;
                cur++;
            }
            words.Add((aligned, word, strb));
        }

        var tcs = new TaskCompletionSource<AxiLiteTransactionResult>(TaskCreationOptions.None);
        int remaining = words.Count;
        AxiResponse worst = AxiResponse.Okay;
        activeOps++;
        byte[] copy = data.ToArray();

        foreach (var (addr, wdata, wstrb) in words)
        {
            awQueue.Enqueue((addr, prot));
            wQueue.Enqueue((wdata, wstrb));
            bWaiters.Enqueue(resp =>
            {
                if ((byte)resp > (byte)worst) worst = resp;
                if (--remaining == 0)
                {
                    activeOps--;
                    NotifyIdle();
                    tcs.TrySetResult(new AxiLiteTransactionResult(address, copy, worst));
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

    /// <summary>Initiates a non-blocking read split automatically across bus-aligned words.</summary>
    public Task<AxiLiteTransactionResult> InitRead(ulong address, int length, byte prot = 0, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ct.ThrowIfCancellationRequested();
        EnsureStarted();
        if (length == 0) return Task.FromResult(new AxiLiteTransactionResult(address, [], AxiResponse.Okay));

        var beats = new List<(ulong Addr, int StartLane, int Count, int DstOffset)>();
        int pos = 0;
        ulong cur = address;
        while (pos < length)
        {
            ulong aligned = (cur / (ulong)busBytes) * (ulong)busBytes;
            int startLane = (int)(cur - aligned);
            int take = Math.Min(length - pos, busBytes - startLane);
            beats.Add((aligned, startLane, take, pos));
            pos += take;
            cur += (ulong)take;
        }

        byte[] dst = new byte[length];
        var tcs = new TaskCompletionSource<AxiLiteTransactionResult>(TaskCreationOptions.None);
        int remaining = beats.Count;
        AxiResponse worst = AxiResponse.Okay;
        activeOps++;

        foreach (var (addr, startLane, take, dstOffset) in beats)
        {
            arQueue.Enqueue((addr, prot));
            rWaiters.Enqueue((startLane, take, dst, dstOffset, resp =>
            {
                if ((byte)resp > (byte)worst) worst = resp;
                if (--remaining == 0)
                {
                    activeOps--;
                    NotifyIdle();
                    tcs.TrySetResult(new AxiLiteTransactionResult(address, dst, worst));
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

    /// <inheritdoc />
    public override async Task<byte[]> ReadAsync(ulong address, int length, CancellationToken ct = default)
        => (await InitRead(address, length, 0, ct)).Data;

    /// <inheritdoc />
    public override Task WriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
        => InitWrite(address, data, 0, ct);

    /// <summary>Executes a single write and returns its <see cref="AxiLiteTransactionResult"/>.</summary>
    public Task<AxiLiteTransactionResult> WriteCheckedAsync(ulong address, ReadOnlyMemory<byte> data, byte prot = 0, CancellationToken ct = default)
        => InitWrite(address, data, prot, ct);

    /// <summary>Executes a single read and returns its <see cref="AxiLiteTransactionResult"/>.</summary>
    public Task<AxiLiteTransactionResult> ReadCheckedAsync(ulong address, int length, byte prot = 0, CancellationToken ct = default)
        => InitRead(address, length, prot, ct);

    /// <summary>Waits until all pending reads and writes complete.</summary>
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
        arTask = ArLoopAsync(token);
        rTask = RLoopAsync(token);
    }

    async Task AwLoopAsync(CancellationToken ct)
    {
        ulong cycle = 0;
        bool driving = false;
        while (!ct.IsCancellationRequested)
        {
            if (bus.IsInReset) { bus.AwValid.Write(false); driving = false; await bus.Clock.RisingEdgeAsync(ct); continue; }
            if (!driving && awQueue.Count > 0 && !AwPause.ShouldPause(cycle))
            {
                var (addr, prot) = awQueue.Peek();
                bus.AwAddr.WriteUInt64(addr);
                bus.AwProt?.WriteUInt64(prot);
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
                    var (addr, prot) = awQueue.Peek();
                    bus.AwAddr.WriteUInt64(addr);
                    bus.AwProt?.WriteUInt64(prot);
                    bus.AwValid.Write(true);
                    driving = true;
                }
                else bus.AwValid.Write(false);
            }
        }
    }

    async Task WLoopAsync(CancellationToken ct)
    {
        ulong cycle = 0;
        bool driving = false;
        while (!ct.IsCancellationRequested)
        {
            if (bus.IsInReset) { bus.WValid.Write(false); driving = false; await bus.Clock.RisingEdgeAsync(ct); continue; }
            if (!driving && wQueue.Count > 0 && !WPause.ShouldPause(cycle))
            {
                var (wd, ws) = wQueue.Peek();
                bus.WData.WriteBigInt(wd);
                bus.WStrb.WriteBigInt(ws);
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
                    var (wd, ws) = wQueue.Peek();
                    bus.WData.WriteBigInt(wd);
                    bus.WStrb.WriteBigInt(ws);
                    bus.WValid.Write(true);
                    driving = true;
                }
                else bus.WValid.Write(false);
            }
        }
    }

    async Task BLoopAsync(CancellationToken ct)
    {
        ulong cycle = 0;
        while (!ct.IsCancellationRequested)
        {
            if (bus.IsInReset) { bus.BReady.Write(false); await bus.Clock.RisingEdgeAsync(ct); continue; }
            bool ready = !BPause.ShouldPause(cycle++);
            bus.BReady.Write(ready);
            await bus.Clock.RisingEdgeAsync(ct);
            if (ready && bus.BValid.Read() && bWaiters.Count > 0)
            {
                var resp = (AxiResponse)(byte)bus.BResp.ReadUInt64();
                bWaiters.Dequeue()(resp);
            }
        }
    }

    async Task ArLoopAsync(CancellationToken ct)
    {
        ulong cycle = 0;
        bool driving = false;
        while (!ct.IsCancellationRequested)
        {
            if (bus.IsInReset) { bus.ArValid.Write(false); driving = false; await bus.Clock.RisingEdgeAsync(ct); continue; }
            if (!driving && arQueue.Count > 0 && !ArPause.ShouldPause(cycle))
            {
                var (addr, prot) = arQueue.Peek();
                bus.ArAddr.WriteUInt64(addr);
                bus.ArProt?.WriteUInt64(prot);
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
                    var (addr, prot) = arQueue.Peek();
                    bus.ArAddr.WriteUInt64(addr);
                    bus.ArProt?.WriteUInt64(prot);
                    bus.ArValid.Write(true);
                    driving = true;
                }
                else bus.ArValid.Write(false);
            }
        }
    }

    async Task RLoopAsync(CancellationToken ct)
    {
        ulong cycle = 0;
        byte[] scratch = new byte[busBytes];
        while (!ct.IsCancellationRequested)
        {
            if (bus.IsInReset) { bus.RReady.Write(false); await bus.Clock.RisingEdgeAsync(ct); continue; }
            bool ready = !RPause.ShouldPause(cycle++);
            bus.RReady.Write(ready);
            await bus.Clock.RisingEdgeAsync(ct);
            if (ready && bus.RValid.Read() && rWaiters.Count > 0)
            {
                var item = rWaiters.Dequeue();
                var resp = (AxiResponse)(byte)bus.RResp.ReadUInt64();
                bus.RData.ReadBytes(scratch);
                scratch.AsSpan(item.StartLane, item.Count).CopyTo(item.Dst.AsSpan(item.Offset, item.Count));
                item.Done(resp);
            }
        }
    }

    void NotifyIdle()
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

/// <summary>AMBA AXI4-Lite slave handling independent AW/W arrival order, error injection, and <see cref="Region"/> targets.</summary>
public class AxiLiteSlave
{
    readonly AxiLiteBus bus;
    readonly int busBytes;

    /// <summary>Backing memory or address-space target.</summary>
    public Region Target { get; set; }

    /// <summary>Pause generator on <c>AWREADY</c>.</summary>
    public PauseGenerator AwPause { get; set; } = PauseGenerator.Never;
    /// <summary>Pause generator on <c>WREADY</c>.</summary>
    public PauseGenerator WPause { get; set; } = PauseGenerator.Never;
    /// <summary>Pause generator on <c>BVALID</c>.</summary>
    public PauseGenerator BPause { get; set; } = PauseGenerator.Never;
    /// <summary>Pause generator on <c>ARREADY</c>.</summary>
    public PauseGenerator ArPause { get; set; } = PauseGenerator.Never;
    /// <summary>Pause generator on <c>RVALID</c>.</summary>
    public PauseGenerator RPause { get; set; } = PauseGenerator.Never;

    /// <summary>Optional error injection callback receiving <c>(address, isWrite)</c>.</summary>
    public Func<ulong, bool, AxiResponse>? ErrorInjector { get; set; }

    /// <summary>Creates an AXI4-Lite slave bound to <paramref name="bus"/>.</summary>
    public AxiLiteSlave(AxiLiteBus bus, Region? target = null)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        busBytes = bus.BusBytes;
        Target = target ?? new SparseMemoryRegion();
        this.bus.AwReady.Write(false);
        this.bus.WReady.Write(false);
        this.bus.BValid.Write(false);
        this.bus.ArReady.Write(false);
        this.bus.RValid.Write(false);
    }

    /// <summary>Handles an aligned AXI4-Lite write word.</summary>
    protected virtual async Task<AxiResponse> HandleWriteAsync(ulong alignedAddress, byte[] data, byte[] strobe, CancellationToken ct)
    {
        if (ErrorInjector is not null)
        {
            var err = ErrorInjector(alignedAddress, true);
            if (err != AxiResponse.Okay) return err;
        }
        for (int lane = 0; lane < busBytes; lane++)
        {
            if (((strobe[lane >> 3] >> (lane & 7)) & 1) != 0)
                await Target.WriteAsync(alignedAddress + (ulong)lane, new[] { data[lane] }, ct);
        }
        return AxiResponse.Okay;
    }

    /// <summary>Handles an aligned AXI4-Lite read word.</summary>
    protected virtual async Task<(byte[] Data, AxiResponse Response)> HandleReadAsync(ulong alignedAddress, CancellationToken ct)
    {
        if (ErrorInjector is not null)
        {
            var err = ErrorInjector(alignedAddress, false);
            if (err != AxiResponse.Okay) return (new byte[busBytes], err);
        }
        return (await Target.ReadAsync(alignedAddress, busBytes, ct), AxiResponse.Okay);
    }

    /// <summary>Serves all five AXI4-Lite channels until <paramref name="ct"/> is cancelled.</summary>
    public Task ServeAsync(CancellationToken ct)
    {
        var awQueue = new Queue<ulong>();
        var wQueue = new Queue<(byte[] Data, byte[] Strb)>();
        var bQueue = new Queue<AxiResponse>();
        var rQueue = new Queue<(byte[] Data, AxiResponse Resp)>();
        int strbBytes = (busBytes + 7) / 8;

        async Task TryCommitWriteAsync()
        {
            while (awQueue.Count > 0 && wQueue.Count > 0)
            {
                ulong addr = awQueue.Dequeue();
                var (d, s) = wQueue.Dequeue();
                ulong aligned = (addr / (ulong)busBytes) * (ulong)busBytes;
                bQueue.Enqueue(await HandleWriteAsync(aligned, d, s, ct));
            }
        }

        async Task AwLoop()
        {
            ulong cycle = 0;
            while (!ct.IsCancellationRequested)
            {
                if (bus.IsInReset) { bus.AwReady.Write(false); awQueue.Clear(); await bus.Clock.RisingEdgeAsync(ct); continue; }
                bool ready = !AwPause.ShouldPause(cycle++);
                bus.AwReady.Write(ready);
                await bus.Clock.RisingEdgeAsync(ct);
                if (ready && bus.AwValid.Read())
                {
                    awQueue.Enqueue(bus.AwAddr.ReadUInt64());
                    await TryCommitWriteAsync();
                }
            }
        }

        async Task WLoop()
        {
            ulong cycle = 0;
            while (!ct.IsCancellationRequested)
            {
                if (bus.IsInReset) { bus.WReady.Write(false); wQueue.Clear(); await bus.Clock.RisingEdgeAsync(ct); continue; }
                bool ready = !WPause.ShouldPause(cycle++);
                bus.WReady.Write(ready);
                await bus.Clock.RisingEdgeAsync(ct);
                if (ready && bus.WValid.Read())
                {
                    byte[] d = new byte[busBytes];
                    byte[] s = new byte[strbBytes];
                    bus.WData.ReadBytes(d);
                    bus.WStrb.ReadBytes(s);
                    wQueue.Enqueue((d, s));
                    await TryCommitWriteAsync();
                }
            }
        }

        async Task BLoop()
        {
            ulong cycle = 0;
            bool driving = false;
            while (!ct.IsCancellationRequested)
            {
                if (bus.IsInReset) { bus.BValid.Write(false); bQueue.Clear(); driving = false; await bus.Clock.RisingEdgeAsync(ct); continue; }
                if (!driving && bQueue.Count > 0 && !BPause.ShouldPause(cycle))
                {
                    bus.BResp.WriteUInt64((ulong)bQueue.Peek());
                    bus.BValid.Write(true);
                    driving = true;
                }
                cycle++;
                await bus.Clock.RisingEdgeAsync(ct);
                if (driving && bus.BReady.Read())
                {
                    bQueue.Dequeue();
                    driving = false;
                    if (bQueue.Count > 0 && !BPause.ShouldPause(cycle))
                    {
                        bus.BResp.WriteUInt64((ulong)bQueue.Peek());
                        bus.BValid.Write(true);
                        driving = true;
                    }
                    else bus.BValid.Write(false);
                }
            }
        }

        async Task ArLoop()
        {
            ulong cycle = 0;
            while (!ct.IsCancellationRequested)
            {
                if (bus.IsInReset) { bus.ArReady.Write(false); rQueue.Clear(); await bus.Clock.RisingEdgeAsync(ct); continue; }
                bool ready = !ArPause.ShouldPause(cycle++);
                bus.ArReady.Write(ready);
                await bus.Clock.RisingEdgeAsync(ct);
                if (ready && bus.ArValid.Read())
                {
                    ulong aligned = (bus.ArAddr.ReadUInt64() / (ulong)busBytes) * (ulong)busBytes;
                    rQueue.Enqueue(await HandleReadAsync(aligned, ct));
                }
            }
        }

        async Task RLoop()
        {
            ulong cycle = 0;
            bool driving = false;
            while (!ct.IsCancellationRequested)
            {
                if (bus.IsInReset) { bus.RValid.Write(false); driving = false; await bus.Clock.RisingEdgeAsync(ct); continue; }
                if (!driving && rQueue.Count > 0 && !RPause.ShouldPause(cycle))
                {
                    var (d, resp) = rQueue.Peek();
                    bus.RData.WriteBytes(d);
                    bus.RResp.WriteUInt64((ulong)resp);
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
                        var (d, resp) = rQueue.Peek();
                        bus.RData.WriteBytes(d);
                        bus.RResp.WriteUInt64((ulong)resp);
                        bus.RValid.Write(true);
                        driving = true;
                    }
                    else bus.RValid.Write(false);
                }
            }
        }

        return Task.WhenAll(AwLoop(), WLoop(), BLoop(), ArLoop(), RLoop());
    }
}

/// <summary>AXI4-Lite RAM model wrapping <see cref="AxiLiteSlave"/> with backdoor read/write and hex dump helpers.</summary>
public class AxiLiteRam : AxiLiteSlave
{
    /// <summary>Creates an AXI4-Lite RAM bound to <paramref name="bus"/> and optional shared <paramref name="memory"/>.</summary>
    public AxiLiteRam(AxiLiteBus bus, Region? memory = null) : base(bus, memory ?? new SparseMemoryRegion()) { }

    /// <summary>Creates an AXI4-Lite RAM of <paramref name="size"/> bytes.</summary>
    public AxiLiteRam(AxiLiteBus bus, ulong size) : base(bus, new SparseMemoryRegion(size)) { }

    /// <summary>Backdoor read into the RAM backing store.</summary>
    public byte[] Read(ulong address, int length) => Target.ReadBytes(address, length);

    /// <summary>Backdoor write into the RAM backing store.</summary>
    public void Write(ulong address, ReadOnlySpan<byte> data) => Target.WriteBytes(address, data);

    /// <summary>Formats a hex dump from the RAM backing store.</summary>
    public string HexDump(ulong address, int length, string prefix = "AXIL") => Target.HexDump(address, length, prefix);
}

/// <summary>Passive AXI4-Lite bus monitor checking VALID-before-READY rules and recording completed transactions.</summary>
public sealed class AxiLiteMonitor
{
    readonly AxiLiteBus bus;
    readonly List<AxiLiteObservedTransaction> observed = [];

    /// <summary>Creates a passive AXI4-Lite monitor on <paramref name="bus"/>.</summary>
    public AxiLiteMonitor(AxiLiteBus bus, Axi4ProtocolChecker? checker = null)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        Checker = checker ?? new Axi4ProtocolChecker();
    }

    /// <summary>Protocol checker collecting VALID-stability diagnostics.</summary>
    public Axi4ProtocolChecker Checker { get; }

    /// <summary>Observed completed write and read transactions.</summary>
    public IReadOnlyList<AxiLiteObservedTransaction> ObservedTransactions => observed;

    /// <summary>Event raised on each completed write or read transaction.</summary>
    public event Action<AxiLiteObservedTransaction>? TransactionObserved;

    /// <summary>Monitors the bus passively until <paramref name="ct"/> is cancelled.</summary>
    public async Task MonitorAsync(CancellationToken ct)
    {
        int busBytes = bus.BusBytes;
        var awQueue = new Queue<ulong>();
        var wQueue = new Queue<(byte[] Data, ulong Strb)>();
        var bPending = new Queue<(ulong Addr, byte[] Data, ulong Strb)>();
        var arQueue = new Queue<ulong>();

        bool pAwV = false, pAwR = false, pWV = false, pWR = false, pBV = false, pBR = false, pArV = false, pArR = false, pRV = false, pRR = false;

        while (!ct.IsCancellationRequested)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (bus.IsInReset)
            {
                pAwV = pAwR = pWV = pWR = pBV = pBR = pArV = pArR = pRV = pRR = false;
                awQueue.Clear(); wQueue.Clear(); bPending.Clear(); arQueue.Clear();
                continue;
            }

            bool awV = bus.AwValid.Read(), awR = bus.AwReady.Read();
            bool wV = bus.WValid.Read(), wR = bus.WReady.Read();
            bool bV = bus.BValid.Read(), bR = bus.BReady.Read();
            bool arV = bus.ArValid.Read(), arR = bus.ArReady.Read();
            bool rV = bus.RValid.Read(), rR = bus.RReady.Read();

            Checker.CheckValidStability("AW", pAwV, pAwR, awV);
            Checker.CheckValidStability("W", pWV, pWR, wV);
            Checker.CheckValidStability("B", pBV, pBR, bV);
            Checker.CheckValidStability("AR", pArV, pArR, arV);
            Checker.CheckValidStability("R", pRV, pRR, rV);

            pAwV = awV; pAwR = awR; pWV = wV; pWR = wR; pBV = bV; pBR = bR; pArV = arV; pArR = arR; pRV = rV; pRR = rR;

            if (awV && awR) awQueue.Enqueue(bus.AwAddr.ReadUInt64());
            if (wV && wR)
            {
                byte[] d = new byte[busBytes];
                bus.WData.ReadBytes(d);
                wQueue.Enqueue((d, bus.WStrb.ReadUInt64()));
            }
            while (awQueue.Count > 0 && wQueue.Count > 0)
            {
                ulong addr = awQueue.Dequeue();
                var (d, s) = wQueue.Dequeue();
                bPending.Enqueue((addr, d, s));
            }
            if (bV && bR && bPending.Count > 0)
            {
                var (addr, d, s) = bPending.Dequeue();
                var resp = (AxiResponse)(byte)bus.BResp.ReadUInt64();
                var tx = new AxiLiteObservedTransaction(true, addr, d, s, resp, bus.Clock.CurrentTimePs);
                observed.Add(tx);
                TransactionObserved?.Invoke(tx);
            }
            if (arV && arR) arQueue.Enqueue(bus.ArAddr.ReadUInt64());
            if (rV && rR && arQueue.Count > 0)
            {
                ulong addr = arQueue.Dequeue();
                byte[] d = new byte[busBytes];
                bus.RData.ReadBytes(d);
                var resp = (AxiResponse)(byte)bus.RResp.ReadUInt64();
                var tx = new AxiLiteObservedTransaction(false, addr, d, 0UL, resp, bus.Clock.CurrentTimePs);
                observed.Add(tx);
                TransactionObserved?.Invoke(tx);
            }
        }
    }
}
