using System.Numerics;

namespace SharpTestBench.Protocols;

/// <summary>AXI4 burst addressing mode (<c>AWBURST</c> / <c>ARBURST</c>).</summary>
public enum Axi4BurstType : byte
{
    /// <summary>Fixed address burst (FIFO-style access).</summary>
    Fixed = 0,
    /// <summary>Incrementing address burst.</summary>
    Incr = 1,
    /// <summary>Wrapping address burst aligned to burst size (2, 4, 8, or 16 beats).</summary>
    Wrap = 2
}

/// <summary>Width descriptor for 2-bit AXI4 burst type signals.</summary>
public readonly struct Axi4BurstWidth : IWidth
{
    /// <summary>Bit width (2).</summary>
    public static int Bits => 2;
}

/// <summary>Width descriptor for 3-bit AXI4 transfer size signals (<c>AWSIZE</c> / <c>ARSIZE</c>).</summary>
public readonly struct Axi4SizeWidth : IWidth
{
    /// <summary>Bit width (3).</summary>
    public static int Bits => 3;
}

/// <summary>AXI4 write burst request descriptor.</summary>
/// <param name="Id">Transaction ID (<c>AWID</c>).</param>
/// <param name="Address">Start byte address (<c>AWADDR</c>).</param>
/// <param name="Beats">Data words to write (1..256 beats; <c>AWLEN = Beats.Count - 1</c>).</param>
/// <param name="Strobes">Optional per-beat byte write strobes; null defaults to all-ones.</param>
/// <param name="SizeLog2">Log2 of bytes per beat (<c>AWSIZE</c>); negative uses full bus width.</param>
/// <param name="Burst">Burst addressing mode (<c>AWBURST</c>).</param>
public sealed record Axi4WriteRequest(
    ulong Id,
    ulong Address,
    IReadOnlyList<ulong> Beats,
    IReadOnlyList<ulong>? Strobes = null,
    int SizeLog2 = -1,
    Axi4BurstType Burst = Axi4BurstType.Incr);

/// <summary>AXI4 read burst request descriptor.</summary>
/// <param name="Id">Transaction ID (<c>ARID</c>).</param>
/// <param name="Address">Start byte address (<c>ARADDR</c>).</param>
/// <param name="BeatCount">Number of beats (1..256; <c>ARLEN = BeatCount - 1</c>).</param>
/// <param name="SizeLog2">Log2 of bytes per beat (<c>ARSIZE</c>); negative uses full bus width.</param>
/// <param name="Burst">Burst addressing mode (<c>ARBURST</c>).</param>
public sealed record Axi4ReadRequest(
    ulong Id,
    ulong Address,
    int BeatCount,
    int SizeLog2 = -1,
    Axi4BurstType Burst = Axi4BurstType.Incr);

/// <summary>AXI4 write response returned on the B channel.</summary>
/// <param name="Id">Response transaction ID (<c>BID</c>).</param>
/// <param name="Response">AXI response code (<c>BRESP</c>).</param>
public readonly record struct Axi4WriteResponse(ulong Id, AxiResponse Response);

/// <summary>AXI4 read burst response assembled from the R channel.</summary>
/// <param name="Id">Response transaction ID (<c>RID</c>).</param>
/// <param name="Beats">Captured read data beats in arrival order.</param>
/// <param name="Responses">Per-beat <c>RRESP</c> status codes.</param>
public sealed record Axi4ReadResponse(ulong Id, IReadOnlyList<ulong> Beats, IReadOnlyList<AxiResponse> Responses);

/// <summary>AXI4 protocol violation detected by <see cref="Axi4ProtocolChecker"/>.</summary>
/// <param name="Rule">AXI4 specification rule identifier.</param>
/// <param name="Message">Diagnostic details.</param>
public sealed record Axi4ProtocolViolation(string Rule, string Message);

/// <summary>
/// Stateless and stateful AXI4 protocol compliance checker verifying burst length/alignment,
/// 4KB boundary rules, wrap legality, <c>WLAST</c> beat counts, and <c>VALID</c>-before-<c>READY</c> stability.
/// </summary>
public sealed class Axi4ProtocolChecker
{
    readonly List<Axi4ProtocolViolation> violations = [];

    /// <summary>Recorded protocol violations.</summary>
    public IReadOnlyList<Axi4ProtocolViolation> Violations => violations;

    /// <summary>Validates an AXI4 address phase request (shared by AW and AR channels).</summary>
    public void CheckAddressPhase(string channel, ulong address, int beatCount, int sizeLog2, Axi4BurstType burst, int busBytes)
    {
        int beatBytes = 1 << sizeLog2;
        if (sizeLog2 is >= 0 and <= 12 && beatCount >= 1)
        {
            int mask = Axi4Core.__default.CheckAddressPhaseMask(address, beatCount, sizeLog2, (int)burst, busBytes);
            if ((mask & 1) != 0)
                violations.Add(new("AXI4-LEN", $"{channel}: beat count {beatCount} out of legal range 1..256."));
            if ((mask & 2) != 0)
                violations.Add(new("AXI4-SIZE", $"{channel}: transfer size {beatBytes}B exceeds bus width {busBytes}B."));
            if ((mask & 4) != 0)
                violations.Add(new("AXI4-WRAP-LEN", $"{channel}: WRAP burst length {beatCount} must be 2, 4, 8, or 16."));
            if ((mask & 8) != 0)
                violations.Add(new("AXI4-WRAP-ALIGN", $"{channel}: WRAP start address 0x{address:X} is not aligned to {beatBytes}B."));
            if ((mask & 16) != 0)
            {
                ulong alignedStart = (address / (ulong)beatBytes) * (ulong)beatBytes;
                ulong endAddr = alignedStart + ((ulong)beatCount * (ulong)beatBytes) - 1;
                violations.Add(new("AXI4-4KB", $"{channel}: INCR burst 0x{address:X}..0x{endAddr:X} crosses a 4KB boundary."));
            }
            return;
        }

        if (beatCount < 1 || beatCount > 256)
            violations.Add(new("AXI4-LEN", $"{channel}: beat count {beatCount} out of legal range 1..256."));
        if (beatBytes > busBytes)
            violations.Add(new("AXI4-SIZE", $"{channel}: transfer size {beatBytes}B exceeds bus width {busBytes}B."));

        if (burst == Axi4BurstType.Wrap)
        {
            if (beatCount is not (2 or 4 or 8 or 16))
                violations.Add(new("AXI4-WRAP-LEN", $"{channel}: WRAP burst length {beatCount} must be 2, 4, 8, or 16."));
            if ((address % (ulong)beatBytes) != 0)
                violations.Add(new("AXI4-WRAP-ALIGN", $"{channel}: WRAP start address 0x{address:X} is not aligned to {beatBytes}B."));
        }

        if (burst == Axi4BurstType.Incr)
        {
            ulong alignedStart = (address / (ulong)beatBytes) * (ulong)beatBytes;
            ulong endAddr = alignedStart + ((ulong)beatCount * (ulong)beatBytes) - 1;
            if ((address >> 12) != (endAddr >> 12))
                violations.Add(new("AXI4-4KB", $"{channel}: INCR burst 0x{address:X}..0x{endAddr:X} crosses a 4KB boundary."));
        }
    }

    /// <summary>Records a <c>VALID</c>-dropped-before-<c>READY</c> stability violation.</summary>
    public void CheckValidStability(string channel, bool prevValid, bool prevReady, bool curValid)
    {
        if (prevValid && !prevReady && !curValid)
            violations.Add(new("AXI4-HANDSHAKE", $"{channel}: VALID deasserted before READY handshake completed."));
    }

    /// <summary>Records a <c>WLAST</c> beat-count mismatch.</summary>
    public void CheckWriteLast(int observedBeats, int expectedBeats)
    {
        if (observedBeats != expectedBeats)
            violations.Add(new("AXI4-WLAST", $"Observed {observedBeats} W beats before WLAST, expected {expectedBeats}."));
    }

    /// <summary>Throws <see cref="InvalidOperationException"/> if any AXI4 protocol violations were recorded.</summary>
    public void ThrowIfViolated()
    {
        if (violations.Count == 0) return;
        throw new InvalidOperationException("AXI4 protocol violation(s): " + string.Join("; ", violations.Select(v => $"[{v.Rule}] {v.Message}")));
    }
}

/// <summary>Compile-time width-checked full AXI4 5-channel signal bundle.</summary>
/// <typeparam name="TId">Transaction ID width.</typeparam>
/// <typeparam name="TAddr">Address width.</typeparam>
/// <typeparam name="TData">Data bus width (multiple of 8 bits).</typeparam>
/// <typeparam name="TStrb">Write strobe width (<c>TData / 8</c>).</typeparam>
public sealed class Axi4Bus<TId, TAddr, TData, TStrb>
    where TId : struct, IWidth
    where TAddr : struct, IWidth
    where TData : struct, IWidth
    where TStrb : struct, IWidth
{
    /// <summary>Creates a width-verified AXI4 bus bundle.</summary>
    public Axi4Bus()
    {
        if (TData.Bits % 8 != 0 || TStrb.Bits != TData.Bits / 8)
            throw new ArgumentException($"TStrb width ({TStrb.Bits}) must equal TData/8 ({TData.Bits / 8}).");
    }

    /// <summary>Shared AXI4 clock.</summary>
    public required IProtocolClock Clock { get; init; }

    // Write Address (AW)
    /// <summary>Write address ID (<c>AWID</c>).</summary>
    public required IVectorPin<TId> AwId { get; init; }
    /// <summary>Write address (<c>AWADDR</c>).</summary>
    public required IVectorPin<TAddr> AwAddr { get; init; }
    /// <summary>Write burst length minus one (<c>AWLEN</c>).</summary>
    public required IVectorPin<W8> AwLen { get; init; }
    /// <summary>Write transfer size log2 (<c>AWSIZE</c>).</summary>
    public required IVectorPin<Axi4SizeWidth> AwSize { get; init; }
    /// <summary>Write burst type (<c>AWBURST</c>).</summary>
    public required IVectorPin<Axi4BurstWidth> AwBurst { get; init; }
    /// <summary>Write address valid (<c>AWVALID</c>).</summary>
    public required IBitPin AwValid { get; init; }
    /// <summary>Write address ready (<c>AWREADY</c>).</summary>
    public required IBitPin AwReady { get; init; }

    // Write Data (W)
    /// <summary>Write data (<c>WDATA</c>).</summary>
    public required IVectorPin<TData> WData { get; init; }
    /// <summary>Write byte strobes (<c>WSTRB</c>).</summary>
    public required IVectorPin<TStrb> WStrb { get; init; }
    /// <summary>Write last beat indicator (<c>WLAST</c>).</summary>
    public required IBitPin WLast { get; init; }
    /// <summary>Write data valid (<c>WVALID</c>).</summary>
    public required IBitPin WValid { get; init; }
    /// <summary>Write data ready (<c>WREADY</c>).</summary>
    public required IBitPin WReady { get; init; }

    // Write Response (B)
    /// <summary>Write response ID (<c>BID</c>).</summary>
    public required IVectorPin<TId> BId { get; init; }
    /// <summary>Write response status (<c>BRESP</c>).</summary>
    public required IVectorPin<AxiRespWidth> BResp { get; init; }
    /// <summary>Write response valid (<c>BVALID</c>).</summary>
    public required IBitPin BValid { get; init; }
    /// <summary>Write response ready (<c>BREADY</c>).</summary>
    public required IBitPin BReady { get; init; }

    // Read Address (AR)
    /// <summary>Read address ID (<c>ARID</c>).</summary>
    public required IVectorPin<TId> ArId { get; init; }
    /// <summary>Read address (<c>ARADDR</c>).</summary>
    public required IVectorPin<TAddr> ArAddr { get; init; }
    /// <summary>Read burst length minus one (<c>ARLEN</c>).</summary>
    public required IVectorPin<W8> ArLen { get; init; }
    /// <summary>Read transfer size log2 (<c>ARSIZE</c>).</summary>
    public required IVectorPin<Axi4SizeWidth> ArSize { get; init; }
    /// <summary>Read burst type (<c>ARBURST</c>).</summary>
    public required IVectorPin<Axi4BurstWidth> ArBurst { get; init; }
    /// <summary>Read address valid (<c>ARVALID</c>).</summary>
    public required IBitPin ArValid { get; init; }
    /// <summary>Read address ready (<c>ARREADY</c>).</summary>
    public required IBitPin ArReady { get; init; }

    // Read Data (R)
    /// <summary>Read response ID (<c>RID</c>).</summary>
    public required IVectorPin<TId> RId { get; init; }
    /// <summary>Read data (<c>RDATA</c>).</summary>
    public required IVectorPin<TData> RData { get; init; }
    /// <summary>Read response status (<c>RRESP</c>).</summary>
    public required IVectorPin<AxiRespWidth> RResp { get; init; }
    /// <summary>Read last beat indicator (<c>RLAST</c>).</summary>
    public required IBitPin RLast { get; init; }
    /// <summary>Read data valid (<c>RVALID</c>).</summary>
    public required IBitPin RValid { get; init; }
    /// <summary>Read data ready (<c>RREADY</c>).</summary>
    public required IBitPin RReady { get; init; }
}

/// <summary>AXI4 burst addressing utility implementing FIXED, INCR, and WRAP beat address calculation.</summary>
public static class Axi4Addressing
{
    /// <summary>Computes the byte address for beat index <paramref name="beatIndex"/> of an AXI4 burst.</summary>
    public static ulong ComputeBeatAddress(ulong startAddress, int beatIndex, int beatCount, int sizeLog2, Axi4BurstType burst)
    {
        if (sizeLog2 is >= 0 and <= 12 && beatIndex >= 0 && beatCount >= 1)
            return Axi4Core.__default.ComputeBeatAddress(startAddress, beatIndex, beatCount, sizeLog2, (int)burst);

        ulong beatBytes = 1UL << sizeLog2;
        if (burst == Axi4BurstType.Fixed) return startAddress;
        ulong alignedStart = (startAddress / beatBytes) * beatBytes;
        if (burst == Axi4BurstType.Incr)
            return beatIndex == 0 ? startAddress : alignedStart + ((ulong)beatIndex * beatBytes);

        // WRAP burst wraps within (beatCount * beatBytes) boundary.
        ulong wrapBytes = (ulong)beatCount * beatBytes;
        ulong wrapBoundary = (startAddress / wrapBytes) * wrapBytes;
        ulong offset = (alignedStart - wrapBoundary) + ((ulong)beatIndex * beatBytes);
        return wrapBoundary + (offset % wrapBytes);
    }
}

/// <summary>Full AXI4 master BFM supporting multi-beat FIXED/INCR/WRAP bursts, narrow strobes, and pipelined IDs.</summary>
public sealed class Axi4Master<TId, TAddr, TData, TStrb>
    where TId : struct, IWidth
    where TAddr : struct, IWidth
    where TData : struct, IWidth
    where TStrb : struct, IWidth
{
    readonly Axi4Bus<TId, TAddr, TData, TStrb> bus;
    readonly Axi4ProtocolChecker? checker;
    readonly int defaultSizeLog2;
    readonly ulong fullStrbMask;

    /// <summary>Creates an AXI4 master bound to <paramref name="bus"/> with optional protocol checking.</summary>
    public Axi4Master(Axi4Bus<TId, TAddr, TData, TStrb> bus, Axi4ProtocolChecker? checker = null)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        this.checker = checker;
        int busBytes = TStrb.Bits;
        defaultSizeLog2 = BitOperations.Log2((uint)busBytes);
        fullStrbMask = busBytes >= 64 ? ulong.MaxValue : (1UL << busBytes) - 1UL;
    }

    /// <summary>Executes an AXI4 write burst and awaits its matching B-channel response.</summary>
    public async Task<Axi4WriteResponse> WriteBurstAsync(Axi4WriteRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Beats.Count < 1 || request.Beats.Count > 256)
            throw new ArgumentOutOfRangeException(nameof(request), "AXI4 write bursts require 1..256 beats.");
        int sizeLog2 = request.SizeLog2 >= 0 ? request.SizeLog2 : defaultSizeLog2;
        checker?.CheckAddressPhase("AW", request.Address, request.Beats.Count, sizeLog2, request.Burst, TStrb.Bits);

        // Drive AW channel.
        bus.AwId.Write(new UInt<TId>(request.Id));
        bus.AwAddr.Write(new UInt<TAddr>(request.Address));
        bus.AwLen.Write(new UInt<W8>((ulong)(request.Beats.Count - 1)));
        bus.AwSize.Write(new UInt<Axi4SizeWidth>((ulong)sizeLog2));
        bus.AwBurst.Write(new UInt<Axi4BurstWidth>((ulong)request.Burst));
        bus.AwValid.Write(true);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
            if (bus.AwReady.Read()) break;
        }
        bus.AwValid.Write(false);

        // Drive W beats.
        for (int i = 0; i < request.Beats.Count; i++)
        {
            ulong strb = request.Strobes is not null ? request.Strobes[i] : fullStrbMask;
            bus.WData.Write(new UInt<TData>(request.Beats[i]));
            bus.WStrb.Write(new UInt<TStrb>(strb));
            bus.WLast.Write(i == request.Beats.Count - 1);
            bus.WValid.Write(true);

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                if (bus.WReady.Read()) break;
            }
        }
        bus.WValid.Write(false);
        bus.WLast.Write(false);

        // Wait for B response.
        bus.BReady.Write(true);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                if (bus.BValid.Read())
                {
                    ulong bid = (ulong)bus.BId.Read().Value;
                    var resp = (AxiResponse)(byte)(ulong)bus.BResp.Read().Value;
                    return new Axi4WriteResponse(bid, resp);
                }
            }
        }
        finally
        {
            bus.BReady.Write(false);
        }
    }

    /// <summary>Executes an AXI4 read burst and returns all received beats and per-beat responses.</summary>
    public async Task<Axi4ReadResponse> ReadBurstAsync(Axi4ReadRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.BeatCount < 1 || request.BeatCount > 256)
            throw new ArgumentOutOfRangeException(nameof(request), "AXI4 read bursts require 1..256 beats.");
        int sizeLog2 = request.SizeLog2 >= 0 ? request.SizeLog2 : defaultSizeLog2;
        checker?.CheckAddressPhase("AR", request.Address, request.BeatCount, sizeLog2, request.Burst, TStrb.Bits);

        bus.ArId.Write(new UInt<TId>(request.Id));
        bus.ArAddr.Write(new UInt<TAddr>(request.Address));
        bus.ArLen.Write(new UInt<W8>((ulong)(request.BeatCount - 1)));
        bus.ArSize.Write(new UInt<Axi4SizeWidth>((ulong)sizeLog2));
        bus.ArBurst.Write(new UInt<Axi4BurstWidth>((ulong)request.Burst));
        bus.ArValid.Write(true);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
            if (bus.ArReady.Read()) break;
        }
        bus.ArValid.Write(false);

        var beats = new List<ulong>(request.BeatCount);
        var resps = new List<AxiResponse>(request.BeatCount);
        ulong rid = request.Id;
        bus.RReady.Write(true);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                if (bus.RValid.Read())
                {
                    rid = (ulong)bus.RId.Read().Value;
                    beats.Add((ulong)bus.RData.Read().Value);
                    resps.Add((AxiResponse)(byte)(ulong)bus.RResp.Read().Value);
                    if (bus.RLast.Read()) break;
                }
            }
        }
        finally
        {
            bus.RReady.Write(false);
        }
        return new Axi4ReadResponse(rid, beats, resps);
    }
}

/// <summary>
/// Full AXI4 sparse byte-addressed slave memory model supporting FIXED, INCR, and WRAP bursts,
/// narrow/unaligned write strobes, protocol compliance checks, and deterministic read/write responses.
/// </summary>
public sealed class Axi4SlaveMemory<TId, TAddr, TData, TStrb>
    where TId : struct, IWidth
    where TAddr : struct, IWidth
    where TData : struct, IWidth
    where TStrb : struct, IWidth
{
    readonly Axi4Bus<TId, TAddr, TData, TStrb> bus;
    readonly Axi4ProtocolChecker? checker;
    readonly Dictionary<ulong, byte> memory = [];
    readonly int busBytes = TStrb.Bits;

    /// <summary>Creates a sparse AXI4 slave memory model bound to <paramref name="bus"/>.</summary>
    public Axi4SlaveMemory(Axi4Bus<TId, TAddr, TData, TStrb> bus, Axi4ProtocolChecker? checker = null)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        this.checker = checker;
    }

    /// <summary>Reads a single byte from the sparse backing store (unwritten bytes read as 0).</summary>
    public byte ReadByte(ulong address) => memory.TryGetValue(address, out byte b) ? b : (byte)0;

    /// <summary>Writes a single byte directly into the sparse backing store (backdoor initialization).</summary>
    public void WriteByte(ulong address, byte value) => memory[address] = value;

    /// <summary>Serves AXI4 write and read bursts concurrently until <paramref name="ct"/> is cancelled.</summary>
    public async Task ServeAsync(CancellationToken ct)
    {
        var writeTask = ServeWritesAsync(ct);
        var readTask = ServeReadsAsync(ct);
        await Task.WhenAll(writeTask, readTask).ConfigureAwait(false);
    }

    async Task ServeWritesAsync(CancellationToken ct)
    {
        bus.AwReady.Write(true);
        bus.WReady.Write(false);
        bus.BValid.Write(false);
        while (!ct.IsCancellationRequested)
        {
            await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
            if (!bus.AwValid.Read()) continue;

            ulong id = (ulong)bus.AwId.Read().Value;
            ulong addr = (ulong)bus.AwAddr.Read().Value;
            int beats = (int)(ulong)bus.AwLen.Read().Value + 1;
            int sizeLog2 = (int)(ulong)bus.AwSize.Read().Value;
            var burst = (Axi4BurstType)(byte)(ulong)bus.AwBurst.Read().Value;
            checker?.CheckAddressPhase("AW", addr, beats, sizeLog2, burst, busBytes);

            bus.AwReady.Write(false);
            bus.WReady.Write(true);
            int observed = 0;
            while (true)
            {
                await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                if (!bus.WValid.Read()) continue;
                ulong data = (ulong)bus.WData.Read().Value;
                ulong strb = (ulong)bus.WStrb.Read().Value;
                bool last = bus.WLast.Read();
                ulong beatAddr = Axi4Addressing.ComputeBeatAddress(addr, observed, beats, sizeLog2, burst);
                ulong laneBase = (beatAddr / (ulong)busBytes) * (ulong)busBytes;
                for (int lane = 0; lane < busBytes; lane++)
                {
                    if (((strb >> lane) & 1UL) != 0)
                        memory[laneBase + (ulong)lane] = (byte)((data >> (lane * 8)) & 0xFFUL);
                }
                observed++;
                if (last) break;
            }
            checker?.CheckWriteLast(observed, beats);
            bus.WReady.Write(false);

            bus.BId.Write(new UInt<TId>(id));
            bus.BResp.Write(new UInt<AxiRespWidth>((ulong)AxiResponse.Okay));
            bus.BValid.Write(true);
            while (true)
            {
                await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                if (bus.BReady.Read()) break;
            }
            bus.BValid.Write(false);
            bus.AwReady.Write(true);
        }
    }

    async Task ServeReadsAsync(CancellationToken ct)
    {
        bus.ArReady.Write(true);
        bus.RValid.Write(false);
        bus.RLast.Write(false);
        while (!ct.IsCancellationRequested)
        {
            await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
            if (!bus.ArValid.Read()) continue;

            ulong id = (ulong)bus.ArId.Read().Value;
            ulong addr = (ulong)bus.ArAddr.Read().Value;
            int beats = (int)(ulong)bus.ArLen.Read().Value + 1;
            int sizeLog2 = (int)(ulong)bus.ArSize.Read().Value;
            var burst = (Axi4BurstType)(byte)(ulong)bus.ArBurst.Read().Value;
            checker?.CheckAddressPhase("AR", addr, beats, sizeLog2, burst, busBytes);

            bus.ArReady.Write(false);
            for (int i = 0; i < beats; i++)
            {
                ulong beatAddr = Axi4Addressing.ComputeBeatAddress(addr, i, beats, sizeLog2, burst);
                ulong laneBase = (beatAddr / (ulong)busBytes) * (ulong)busBytes;
                ulong word = 0;
                for (int lane = 0; lane < busBytes; lane++)
                {
                    if (memory.TryGetValue(laneBase + (ulong)lane, out byte b))
                        word |= ((ulong)b) << (lane * 8);
                }
                bus.RId.Write(new UInt<TId>(id));
                bus.RData.Write(new UInt<TData>(word));
                bus.RResp.Write(new UInt<AxiRespWidth>((ulong)AxiResponse.Okay));
                bus.RLast.Write(i == beats - 1);
                bus.RValid.Write(true);
                while (true)
                {
                    await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                    if (bus.RReady.Read()) break;
                }
            }
            bus.RValid.Write(false);
            bus.RLast.Write(false);
            bus.ArReady.Write(true);
        }
    }
}
