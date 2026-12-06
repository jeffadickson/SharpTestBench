using System.Buffers.Binary;

namespace SharpTestBench.Protocols;

/// <summary>TileLink Channel A opcodes across TL-UL, TL-UH, and TL-C.</summary>
public enum TileLinkFullAOpcode : byte
{
    /// <summary>Full beat-aligned write (TL-UL/UH/C).</summary>
    PutFullData = 0,
    /// <summary>Byte-masked write (TL-UL/UH/C).</summary>
    PutPartialData = 1,
    /// <summary>Atomic arithmetic read-modify-write (TL-UH).</summary>
    ArithmeticData = 2,
    /// <summary>Atomic bitwise logical read-modify-write (TL-UH).</summary>
    LogicalData = 3,
    /// <summary>Read request (TL-UL/UH/C).</summary>
    Get = 4,
    /// <summary>Cache prefetch hint (TL-UH).</summary>
    Intent = 5,
    /// <summary>Acquire shared/unique cached block data and permissions (TL-C).</summary>
    AcquireBlock = 6,
    /// <summary>Acquire permissions without data transfer (TL-C).</summary>
    AcquirePerm = 7
}

/// <summary>TileLink Channel A <c>a_param</c> operation codes for <see cref="TileLinkFullAOpcode.ArithmeticData"/>.</summary>
public enum TileLinkArithmeticParam : byte
{
    /// <summary>Signed minimum.</summary>
    Min = 0,
    /// <summary>Signed maximum.</summary>
    Max = 1,
    /// <summary>Unsigned minimum.</summary>
    MinU = 2,
    /// <summary>Unsigned maximum.</summary>
    MaxU = 3,
    /// <summary>Two's complement addition.</summary>
    Add = 4
}

/// <summary>TileLink Channel A <c>a_param</c> operation codes for <see cref="TileLinkFullAOpcode.LogicalData"/>.</summary>
public enum TileLinkLogicalParam : byte
{
    /// <summary>Bitwise XOR.</summary>
    Xor = 0,
    /// <summary>Bitwise OR.</summary>
    Or = 1,
    /// <summary>Bitwise AND.</summary>
    And = 2,
    /// <summary>Atomic swap.</summary>
    Swap = 3
}

/// <summary>TileLink Channel B probe opcodes (TL-C).</summary>
public enum TileLinkBOpcode : byte
{
    /// <summary>Probe requesting cached block downgrade with data permission check.</summary>
    ProbeBlock = 6,
    /// <summary>Probe requesting permission downgrade without needing block data.</summary>
    ProbePerm = 7
}

/// <summary>TileLink Channel C release and probe-ack opcodes (TL-C).</summary>
public enum TileLinkCOpcode : byte
{
    /// <summary>Probe acknowledgement without dirty data.</summary>
    ProbeAck = 4,
    /// <summary>Probe acknowledgement returning dirty cached data.</summary>
    ProbeAckData = 5,
    /// <summary>Voluntary cache block eviction without dirty data.</summary>
    Release = 6,
    /// <summary>Voluntary cache block writeback with dirty data.</summary>
    ReleaseData = 7
}

/// <summary>TileLink Channel D response opcodes across TL-UL, TL-UH, and TL-C.</summary>
public enum TileLinkFullDOpcode : byte
{
    /// <summary>Write or Intent acknowledgement.</summary>
    AccessAck = 0,
    /// <summary>Read or atomic data response.</summary>
    AccessAckData = 1,
    /// <summary>Hint acknowledgement.</summary>
    HintAck = 2,
    /// <summary>Acquire permission grant without data (TL-C).</summary>
    Grant = 4,
    /// <summary>Acquire block grant carrying block data (TL-C).</summary>
    GrantData = 5,
    /// <summary>Voluntary release acknowledgement (TL-C).</summary>
    ReleaseAck = 6
}

/// <summary>TileLink-C grow transitions requested via <c>Acquire</c>.</summary>
public enum TileLinkGrowPermissions : byte
{
    /// <summary>None to Branch (shared read-only).</summary>
    NtoB = 0,
    /// <summary>None to Trunk (unique read/write).</summary>
    NtoT = 1,
    /// <summary>Branch to Trunk (upgrade shared to unique).</summary>
    BtoT = 2
}

/// <summary>TileLink-C prune and report permission transitions carried by <c>ProbeAck</c> and <c>Release</c>.</summary>
public enum TileLinkShrinkPermissions : byte
{
    /// <summary>Trunk to Branch.</summary>
    TtoB = 0,
    /// <summary>Trunk to None.</summary>
    TtoN = 1,
    /// <summary>Branch to None.</summary>
    BtoN = 2,
    /// <summary>Trunk to Trunk (no change).</summary>
    TtoT = 3,
    /// <summary>Branch to Branch (no change).</summary>
    BtoB = 4,
    /// <summary>None to None (no change).</summary>
    NtoN = 5
}

/// <summary>TileLink-C target cache permission caps sent in <c>Probe</c> and <c>Grant</c>.</summary>
public enum TileLinkCapPermissions : byte
{
    /// <summary>Permitted up to Trunk (read/write unique).</summary>
    ToT = 0,
    /// <summary>Permitted up to Branch (read-only shared).</summary>
    ToB = 1,
    /// <summary>Must invalidate to None.</summary>
    ToN = 2
}

/// <summary>Arbitrary-width TileLink-UH signal bundle (Channels A &amp; D) supporting bursts and atomic operations.</summary>
public class TileLinkUHBus
{
    /// <summary>Reference bus clock.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Optional reset pin.</summary>
    public IBitPin? Reset { get; init; }
    /// <summary>True when <see cref="Reset"/> is active-high.</summary>
    public bool ResetActiveHigh { get; init; }

    /// <summary>Channel A valid.</summary>
    public required IBitPin AValid { get; init; }
    /// <summary>Channel A ready.</summary>
    public required IBitPin AReady { get; init; }
    /// <summary>Channel A opcode.</summary>
    public required IWideVectorPin AOpcode { get; init; }
    /// <summary>Channel A param.</summary>
    public required IWideVectorPin AParam { get; init; }
    /// <summary>Channel A log2(transfer size bytes).</summary>
    public required IWideVectorPin ASize { get; init; }
    /// <summary>Channel A source ID.</summary>
    public required IWideVectorPin ASource { get; init; }
    /// <summary>Channel A byte address.</summary>
    public required IWideVectorPin AAddress { get; init; }
    /// <summary>Channel A byte lane mask.</summary>
    public required IWideVectorPin AMask { get; init; }
    /// <summary>Channel A write data.</summary>
    public required IWideVectorPin AData { get; init; }
    /// <summary>Optional Channel A corrupt indicator.</summary>
    public IBitPin? ACorrupt { get; init; }

    /// <summary>Channel D valid.</summary>
    public required IBitPin DValid { get; init; }
    /// <summary>Channel D ready.</summary>
    public required IBitPin DReady { get; init; }
    /// <summary>Channel D opcode.</summary>
    public required IWideVectorPin DOpcode { get; init; }
    /// <summary>Channel D param.</summary>
    public required IWideVectorPin DParam { get; init; }
    /// <summary>Channel D log2(transfer size bytes).</summary>
    public required IWideVectorPin DSize { get; init; }
    /// <summary>Channel D source ID.</summary>
    public required IWideVectorPin DSource { get; init; }
    /// <summary>Optional Channel D denied flag.</summary>
    public IBitPin? DDenied { get; init; }
    /// <summary>Optional Channel D corrupt flag.</summary>
    public IBitPin? DCorrupt { get; init; }
    /// <summary>Channel D read/atomic response data.</summary>
    public required IWideVectorPin DData { get; init; }

    /// <summary>Width of Channel A/D data bus in bytes.</summary>
    public int DataWidthBytes => Math.Max(1, AData.Width / 8);

    /// <summary>True when <see cref="Reset"/> is currently asserted.</summary>
    public bool IsInReset => Reset is not null && Reset.Read() == ResetActiveHigh;

    /// <summary>Auto-wires a <see cref="TileLinkUHBus"/> using <paramref name="resolver"/> and <paramref name="prefix"/>.</summary>
    public static TileLinkUHBus FromPrefix(IPinResolver resolver, IProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(clock);
        IBitPin? rst = reset ?? resolver.OptionalBit(prefix, "reset", "rst", "aresetn", "rst_n");
        return new TileLinkUHBus
        {
            Clock = clock,
            Reset = rst,
            ResetActiveHigh = resetActiveHigh,
            AValid = resolver.RequireBit(prefix, "a_valid", "a_bits_valid"),
            AReady = resolver.RequireBit(prefix, "a_ready", "a_bits_ready"),
            AOpcode = resolver.RequireWide(prefix, "a_opcode", "a_bits_opcode"),
            AParam = resolver.RequireWide(prefix, "a_param", "a_bits_param"),
            ASize = resolver.RequireWide(prefix, "a_size", "a_bits_size"),
            ASource = resolver.RequireWide(prefix, "a_source", "a_bits_source"),
            AAddress = resolver.RequireWide(prefix, "a_address", "a_bits_address"),
            AMask = resolver.RequireWide(prefix, "a_mask", "a_bits_mask"),
            AData = resolver.RequireWide(prefix, "a_data", "a_bits_data"),
            ACorrupt = resolver.OptionalBit(prefix, "a_corrupt", "a_bits_corrupt"),
            DValid = resolver.RequireBit(prefix, "d_valid", "d_bits_valid"),
            DReady = resolver.RequireBit(prefix, "d_ready", "d_bits_ready"),
            DOpcode = resolver.RequireWide(prefix, "d_opcode", "d_bits_opcode"),
            DParam = resolver.RequireWide(prefix, "d_param", "d_bits_param"),
            DSize = resolver.RequireWide(prefix, "d_size", "d_bits_size"),
            DSource = resolver.RequireWide(prefix, "d_source", "d_bits_source"),
            DDenied = resolver.OptionalBit(prefix, "d_denied", "d_bits_denied"),
            DCorrupt = resolver.OptionalBit(prefix, "d_corrupt", "d_bits_corrupt"),
            DData = resolver.RequireWide(prefix, "d_data", "d_bits_data")
        };
    }
}

/// <summary>TileLink-UH master BFM supporting multi-beat bursts (<c>Get</c>, <c>PutFullData</c>, <c>PutPartialData</c>), atomics (<c>ArithmeticData</c>, <c>LogicalData</c>), and <c>Intent</c>.</summary>
public sealed class TileLinkUHMaster : MemoryInterfaceBase
{
    readonly TileLinkUHBus bus;
    readonly SemaphoreSlim mutex = new(1, 1);

    /// <summary>Creates a TileLink-UH master bound to <paramref name="bus"/>.</summary>
    public TileLinkUHMaster(TileLinkUHBus bus, ulong addressSpaceSize = 1UL << 32)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        Size = addressSpaceSize;
        this.bus.AValid.Write(false);
        this.bus.DReady.Write(false);
    }

    /// <inheritdoc />
    public override ulong Size { get; }

    /// <summary>Source ID used for Channel A requests.</summary>
    public uint SourceId { get; set; }

    int MaxLog2BeatBytes => BitOperationsLog2((uint)bus.DataWidthBytes);

    static int BitOperationsLog2(uint v) => System.Numerics.BitOperations.Log2(v);

    async Task SendABeatAsync(TileLinkFullAOpcode op, byte param, byte log2Size, uint source, ulong addr, ulong mask, ReadOnlyMemory<byte> beatBytes, CancellationToken ct)
    {
        bus.AOpcode.WriteUInt64((ulong)op);
        bus.AParam.WriteUInt64(param);
        bus.ASize.WriteUInt64(log2Size);
        bus.ASource.WriteUInt64(source);
        bus.AAddress.WriteUInt64(addr);
        bus.AMask.WriteUInt64(mask);
        bus.AData.WriteBytes(beatBytes.Span);
        bus.ACorrupt?.Write(false);
        bus.AValid.Write(true);
        while (true)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (!bus.IsInReset && bus.AReady.Read()) break;
        }
        bus.AValid.Write(false);
    }

    async Task<(TileLinkFullDOpcode Opcode, byte Param, byte Size, uint Source, byte[] Data, bool Denied, bool Corrupt)> RecvDBeatAsync(CancellationToken ct)
    {
        bus.DReady.Write(true);
        while (true)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (!bus.IsInReset && bus.DValid.Read())
            {
                var op = (TileLinkFullDOpcode)(byte)bus.DOpcode.ReadUInt64();
                byte param = (byte)bus.DParam.ReadUInt64();
                byte size = (byte)bus.DSize.ReadUInt64();
                uint source = (uint)bus.DSource.ReadUInt64();
                byte[] d = new byte[bus.DataWidthBytes];
                bus.DData.ReadBytes(d);
                bool denied = bus.DDenied?.Read() ?? false;
                bool corrupt = bus.DCorrupt?.Read() ?? false;
                bus.DReady.Write(false);
                return (op, param, size, source, d, denied, corrupt);
            }
        }
    }

    /// <summary>Executes an explicit multi-beat TileLink <c>Get</c> starting at naturally aligned <paramref name="address"/>.</summary>
    public async Task<byte[]> GetBurstAsync(ulong address, byte log2Size, CancellationToken ct = default)
    {
        await mutex.WaitAsync(ct);
        try
        {
            int totalBytes = 1 << log2Size;
            int wBytes = bus.DataWidthBytes;
            int beats = Math.Max(1, totalBytes / wBytes);
            ulong fullMask = wBytes >= 64 ? ulong.MaxValue : (1UL << wBytes) - 1UL;
            ulong subMask = totalBytes >= wBytes
                ? fullMask
                : (((1UL << totalBytes) - 1UL) << (int)(address % (ulong)wBytes));

            await SendABeatAsync(TileLinkFullAOpcode.Get, 0, log2Size, SourceId, address, subMask, new byte[wBytes], ct);
            byte[] result = new byte[totalBytes];
            for (int b = 0; b < beats; b++)
            {
                var resp = await RecvDBeatAsync(ct);
                if (resp.Denied) throw new IOException($"TileLink Get denied at 0x{address:X}.");
                if (totalBytes >= wBytes)
                    Array.Copy(resp.Data, 0, result, b * wBytes, wBytes);
                else
                    Array.Copy(resp.Data, (int)(address % (ulong)wBytes), result, 0, totalBytes);
            }
            return result;
        }
        finally { mutex.Release(); }
    }

    /// <summary>Executes a multi-beat TileLink <c>PutFullData</c> burst.</summary>
    public async Task PutBurstAsync(ulong address, byte log2Size, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        await mutex.WaitAsync(ct);
        try
        {
            int totalBytes = 1 << log2Size;
            int wBytes = bus.DataWidthBytes;
            int beats = Math.Max(1, totalBytes / wBytes);
            ulong fullMask = wBytes >= 64 ? ulong.MaxValue : (1UL << wBytes) - 1UL;
            ulong alignedBase = totalBytes >= wBytes ? (address & ~((ulong)wBytes - 1UL)) : address;

            for (int b = 0; b < beats; b++)
            {
                byte[] beatBuf = new byte[wBytes];
                ulong mask;
                if (totalBytes >= wBytes)
                {
                    int copy = Math.Min(wBytes, data.Length - b * wBytes);
                    if (copy > 0) data.Span.Slice(b * wBytes, copy).CopyTo(beatBuf);
                    mask = fullMask;
                }
                else
                {
                    int lane = (int)(address % (ulong)wBytes);
                    int copy = Math.Min(totalBytes, data.Length);
                    data.Span[..copy].CopyTo(beatBuf.AsSpan(lane));
                    mask = ((1UL << totalBytes) - 1UL) << lane;
                }
                await SendABeatAsync(TileLinkFullAOpcode.PutFullData, 0, log2Size, SourceId, alignedBase, mask, beatBuf, ct);
            }
            var resp = await RecvDBeatAsync(ct);
            if (resp.Denied) throw new IOException($"TileLink Put denied at 0x{address:X}.");
        }
        finally { mutex.Release(); }
    }

    /// <summary>Executes an atomic <c>ArithmeticData</c> (<c>Min</c>, <c>Max</c>, <c>MinU</c>, <c>MaxU</c>, <c>Add</c>) returning the previous memory value.</summary>
    public async Task<ulong> AtomicArithmeticAsync(ulong address, TileLinkArithmeticParam op, int operandBytes, ulong operand, CancellationToken ct = default)
    {
        if (operandBytes is not (1 or 2 or 4 or 8)) throw new ArgumentOutOfRangeException(nameof(operandBytes));
        await mutex.WaitAsync(ct);
        try
        {
            byte log2Size = (byte)BitOperationsLog2((uint)operandBytes);
            int wBytes = bus.DataWidthBytes;
            int lane = (int)(address % (ulong)wBytes);
            byte[] beat = new byte[wBytes];
            ulong mask = ((1UL << operandBytes) - 1UL) << lane;
            byte[] opBytes = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(opBytes, operand);
            opBytes.AsSpan(0, operandBytes).CopyTo(beat.AsSpan(lane));

            await SendABeatAsync(TileLinkFullAOpcode.ArithmeticData, (byte)op, log2Size, SourceId, address, mask, beat, ct);
            var resp = await RecvDBeatAsync(ct);
            if (resp.Denied) throw new IOException($"TileLink ArithmeticData denied at 0x{address:X}.");
            byte[] tmp = new byte[8];
            resp.Data.AsSpan(lane, operandBytes).CopyTo(tmp);
            return BinaryPrimitives.ReadUInt64LittleEndian(tmp);
        }
        finally { mutex.Release(); }
    }

    /// <summary>Executes an atomic <c>LogicalData</c> (<c>Xor</c>, <c>Or</c>, <c>And</c>, <c>Swap</c>) returning the previous memory value.</summary>
    public async Task<ulong> AtomicLogicalAsync(ulong address, TileLinkLogicalParam op, int operandBytes, ulong operand, CancellationToken ct = default)
    {
        if (operandBytes is not (1 or 2 or 4 or 8)) throw new ArgumentOutOfRangeException(nameof(operandBytes));
        await mutex.WaitAsync(ct);
        try
        {
            byte log2Size = (byte)BitOperationsLog2((uint)operandBytes);
            int wBytes = bus.DataWidthBytes;
            int lane = (int)(address % (ulong)wBytes);
            byte[] beat = new byte[wBytes];
            ulong mask = ((1UL << operandBytes) - 1UL) << lane;
            byte[] opBytes = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(opBytes, operand);
            opBytes.AsSpan(0, operandBytes).CopyTo(beat.AsSpan(lane));

            await SendABeatAsync(TileLinkFullAOpcode.LogicalData, (byte)op, log2Size, SourceId, address, mask, beat, ct);
            var resp = await RecvDBeatAsync(ct);
            if (resp.Denied) throw new IOException($"TileLink LogicalData denied at 0x{address:X}.");
            byte[] tmp = new byte[8];
            resp.Data.AsSpan(lane, operandBytes).CopyTo(tmp);
            return BinaryPrimitives.ReadUInt64LittleEndian(tmp);
        }
        finally { mutex.Release(); }
    }

    /// <summary>Issues a TileLink-UH <c>Intent</c> prefetch hint and awaits <c>HintAck</c>.</summary>
    public async Task IntentAsync(ulong address, byte log2Size, byte param = 0, CancellationToken ct = default)
    {
        await mutex.WaitAsync(ct);
        try
        {
            await SendABeatAsync(TileLinkFullAOpcode.Intent, param, log2Size, SourceId, address, 0, new byte[bus.DataWidthBytes], ct);
            var resp = await RecvDBeatAsync(ct);
            if (resp.Denied) throw new IOException($"TileLink Intent denied at 0x{address:X}.");
        }
        finally { mutex.Release(); }
    }

    /// <inheritdoc />
    public override async Task<byte[]> ReadAsync(ulong address, int length, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        byte[] result = new byte[length];
        int pos = 0;
        int wBytes = bus.DataWidthBytes;
        while (pos < length)
        {
            ulong cur = address + (ulong)pos;
            int rem = length - pos;
            int chunkLog2 = Math.Min(MaxLog2BeatBytes, BitOperationsLog2((uint)Math.Max(1, Math.Min(rem, wBytes))));
            int chunk = 1 << chunkLog2;
            while ((cur & (ulong)(chunk - 1)) != 0 || chunk > rem)
            {
                chunkLog2--;
                chunk >>= 1;
            }
            byte[] got = await GetBurstAsync(cur, (byte)chunkLog2, ct);
            got.CopyTo(result.AsSpan(pos));
            pos += chunk;
        }
        return result;
    }

    /// <inheritdoc />
    public override async Task WriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        int pos = 0;
        int wBytes = bus.DataWidthBytes;
        while (pos < data.Length)
        {
            ulong cur = address + (ulong)pos;
            int rem = data.Length - pos;
            int chunkLog2 = Math.Min(MaxLog2BeatBytes, BitOperationsLog2((uint)Math.Max(1, Math.Min(rem, wBytes))));
            int chunk = 1 << chunkLog2;
            while ((cur & (ulong)(chunk - 1)) != 0 || chunk > rem)
            {
                chunkLog2--;
                chunk >>= 1;
            }
            await PutBurstAsync(cur, (byte)chunkLog2, data.Slice(pos, chunk), ct);
            pos += chunk;
        }
    }
}

/// <summary>Memory-backed TileLink-UH slave executing burst reads/writes and atomic arithmetic/logical operations.</summary>
public sealed class TileLinkUHSlave : IDisposable
{
    readonly TileLinkUHBus bus;
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;

    /// <summary>Creates and starts a TileLink-UH slave backed by <paramref name="size"/> bytes.</summary>
    public TileLinkUHSlave(TileLinkUHBus bus, int size = 64 * 1024)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        Memory = new MemoryRegion(size);
        this.bus.AReady.Write(false);
        this.bus.DValid.Write(false);
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>Backing RAM region.</summary>
    public MemoryRegion Memory { get; }

    async Task SendDBeatAsync(TileLinkFullDOpcode op, byte param, byte size, uint source, byte[] data, CancellationToken ct)
    {
        bus.DOpcode.WriteUInt64((ulong)op);
        bus.DParam.WriteUInt64(param);
        bus.DSize.WriteUInt64(size);
        bus.DSource.WriteUInt64(source);
        bus.DData.WriteBytes(data);
        bus.DDenied?.Write(false);
        bus.DCorrupt?.Write(false);
        bus.DValid.Write(true);
        while (true)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (!bus.IsInReset && bus.DReady.Read()) break;
        }
        bus.DValid.Write(false);
    }

    static ulong ApplyAtomic(TileLinkFullAOpcode op, byte param, int bytes, ulong oldVal, ulong operand)
    {
        int shift = 64 - bytes * 8;
        if (op == TileLinkFullAOpcode.ArithmeticData)
        {
            long sOld = unchecked((long)(oldVal << shift)) >> shift;
            long sOp = unchecked((long)(operand << shift)) >> shift;
            return (TileLinkArithmeticParam)param switch
            {
                TileLinkArithmeticParam.Min => (ulong)(sOld < sOp ? sOld : sOp),
                TileLinkArithmeticParam.Max => (ulong)(sOld > sOp ? sOld : sOp),
                TileLinkArithmeticParam.MinU => Math.Min(oldVal, operand),
                TileLinkArithmeticParam.MaxU => Math.Max(oldVal, operand),
                _ => oldVal + operand
            };
        }
        return (TileLinkLogicalParam)param switch
        {
            TileLinkLogicalParam.Xor => oldVal ^ operand,
            TileLinkLogicalParam.Or => oldVal | operand,
            TileLinkLogicalParam.And => oldVal & operand,
            _ => operand
        };
    }

    async Task RunAsync(CancellationToken ct)
    {
        int wBytes = bus.DataWidthBytes;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                bus.AReady.Write(true);
                await bus.Clock.RisingEdgeAsync(ct);
                if (bus.IsInReset || !bus.AValid.Read()) continue;

                var op = (TileLinkFullAOpcode)(byte)bus.AOpcode.ReadUInt64();
                byte param = (byte)bus.AParam.ReadUInt64();
                byte size = (byte)bus.ASize.ReadUInt64();
                uint source = (uint)bus.ASource.ReadUInt64();
                ulong addr = bus.AAddress.ReadUInt64();
                ulong mask = bus.AMask.ReadUInt64();
                byte[] beatData = new byte[wBytes];
                bus.AData.ReadBytes(beatData);
                bus.AReady.Write(false);

                int totalBytes = 1 << size;
                int beats = Math.Max(1, totalBytes / wBytes);
                ulong beatBase = addr & ~((ulong)wBytes - 1UL);

                if (op is TileLinkFullAOpcode.PutFullData or TileLinkFullAOpcode.PutPartialData)
                {
                    for (int b = 0; b < beats; b++)
                    {
                        if (b > 0)
                        {
                            bus.AReady.Write(true);
                            while (true)
                            {
                                await bus.Clock.RisingEdgeAsync(ct);
                                if (!bus.IsInReset && bus.AValid.Read()) break;
                            }
                            bus.AData.ReadBytes(beatData);
                            mask = bus.AMask.ReadUInt64();
                            bus.AReady.Write(false);
                        }
                        ulong curBeatAddr = beatBase + (ulong)(b * wBytes);
                        for (int lane = 0; lane < wBytes; lane++)
                        {
                            if (((mask >> lane) & 1UL) == 0) continue;
                            int idx = (int)((curBeatAddr + (ulong)lane) % (ulong)Memory.Size);
                            Memory.Buffer[idx] = beatData[lane];
                        }
                    }
                    await SendDBeatAsync(TileLinkFullDOpcode.AccessAck, 0, size, source, new byte[wBytes], ct);
                }
                else if (op == TileLinkFullAOpcode.Get)
                {
                    for (int b = 0; b < beats; b++)
                    {
                        byte[] resp = new byte[wBytes];
                        ulong curBeatAddr = beatBase + (ulong)(b * wBytes);
                        for (int lane = 0; lane < wBytes; lane++)
                        {
                            int idx = (int)((curBeatAddr + (ulong)lane) % (ulong)Memory.Size);
                            resp[lane] = Memory.Buffer[idx];
                        }
                        await SendDBeatAsync(TileLinkFullDOpcode.AccessAckData, 0, size, source, resp, ct);
                    }
                }
                else if (op is TileLinkFullAOpcode.ArithmeticData or TileLinkFullAOpcode.LogicalData)
                {
                    int opBytes = Math.Clamp(totalBytes, 1, 8);
                    int lane = (int)(addr % (ulong)wBytes);
                    byte[] tmpOld = new byte[8];
                    byte[] tmpOp = new byte[8];
                    for (int i = 0; i < opBytes; i++)
                    {
                        tmpOld[i] = Memory.Buffer[(int)((addr + (ulong)i) % (ulong)Memory.Size)];
                        tmpOp[i] = beatData[lane + i];
                    }
                    ulong oldVal = BinaryPrimitives.ReadUInt64LittleEndian(tmpOld);
                    ulong operand = BinaryPrimitives.ReadUInt64LittleEndian(tmpOp);
                    ulong newVal = ApplyAtomic(op, param, opBytes, oldVal, operand);
                    byte[] tmpNew = new byte[8];
                    BinaryPrimitives.WriteUInt64LittleEndian(tmpNew, newVal);
                    byte[] resp = new byte[wBytes];
                    for (int i = 0; i < opBytes; i++)
                    {
                        Memory.Buffer[(int)((addr + (ulong)i) % (ulong)Memory.Size)] = tmpNew[i];
                        resp[lane + i] = tmpOld[i];
                    }
                    await SendDBeatAsync(TileLinkFullDOpcode.AccessAckData, 0, size, source, resp, ct);
                }
                else if (op == TileLinkFullAOpcode.Intent)
                {
                    await SendDBeatAsync(TileLinkFullDOpcode.HintAck, 0, size, source, new byte[wBytes], ct);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

/// <summary>Full TileLink-C cached coherence signal bundle extending Channels A &amp; D with Channels B, C, and E.</summary>
public sealed class TileLinkCBus : TileLinkUHBus
{
    /// <summary>Channel D sink ID assigned to grants.</summary>
    public required IWideVectorPin DSink { get; init; }

    /// <summary>Channel B valid (Probe).</summary>
    public required IBitPin BValid { get; init; }
    /// <summary>Channel B ready.</summary>
    public required IBitPin BReady { get; init; }
    /// <summary>Channel B opcode.</summary>
    public required IWideVectorPin BOpcode { get; init; }
    /// <summary>Channel B param (<see cref="TileLinkCapPermissions"/>).</summary>
    public required IWideVectorPin BParam { get; init; }
    /// <summary>Channel B log2 block size.</summary>
    public required IWideVectorPin BSize { get; init; }
    /// <summary>Channel B source ID.</summary>
    public required IWideVectorPin BSource { get; init; }
    /// <summary>Channel B address.</summary>
    public required IWideVectorPin BAddress { get; init; }

    /// <summary>Channel C valid (ProbeAck / Release).</summary>
    public required IBitPin CValid { get; init; }
    /// <summary>Channel C ready.</summary>
    public required IBitPin CReady { get; init; }
    /// <summary>Channel C opcode.</summary>
    public required IWideVectorPin COpcode { get; init; }
    /// <summary>Channel C param (<see cref="TileLinkShrinkPermissions"/>).</summary>
    public required IWideVectorPin CParam { get; init; }
    /// <summary>Channel C log2 block size.</summary>
    public required IWideVectorPin CSize { get; init; }
    /// <summary>Channel C source ID.</summary>
    public required IWideVectorPin CSource { get; init; }
    /// <summary>Channel C address.</summary>
    public required IWideVectorPin CAddress { get; init; }
    /// <summary>Channel C writeback data.</summary>
    public required IWideVectorPin CData { get; init; }
    /// <summary>Optional Channel C corrupt bit.</summary>
    public IBitPin? CCorrupt { get; init; }

    /// <summary>Channel E valid (GrantAck).</summary>
    public required IBitPin EValid { get; init; }
    /// <summary>Channel E ready.</summary>
    public required IBitPin EReady { get; init; }
    /// <summary>Channel E sink ID.</summary>
    public required IWideVectorPin ESink { get; init; }

    /// <summary>Creates a virtual in-memory <see cref="TileLinkCBus"/> for coherent simulation.</summary>
    public static TileLinkCBus CreateVirtual(VirtualProtocolClock clock, int dataBits = 64, int addrBits = 32)
    {
        ArgumentNullException.ThrowIfNull(clock);
        int maskBits = Math.Max(1, dataBits / 8);
        return new TileLinkCBus
        {
            Clock = clock,
            AValid = new VirtualBitPin(clock),
            AReady = new VirtualBitPin(clock),
            AOpcode = new VirtualWidePin(3, clock),
            AParam = new VirtualWidePin(3, clock),
            ASize = new VirtualWidePin(4, clock),
            ASource = new VirtualWidePin(8, clock),
            AAddress = new VirtualWidePin(addrBits, clock),
            AMask = new VirtualWidePin(maskBits, clock),
            AData = new VirtualWidePin(dataBits, clock),
            DValid = new VirtualBitPin(clock),
            DReady = new VirtualBitPin(clock),
            DOpcode = new VirtualWidePin(3, clock),
            DParam = new VirtualWidePin(2, clock),
            DSize = new VirtualWidePin(4, clock),
            DSource = new VirtualWidePin(8, clock),
            DSink = new VirtualWidePin(8, clock),
            DData = new VirtualWidePin(dataBits, clock),
            BValid = new VirtualBitPin(clock),
            BReady = new VirtualBitPin(clock),
            BOpcode = new VirtualWidePin(3, clock),
            BParam = new VirtualWidePin(2, clock),
            BSize = new VirtualWidePin(4, clock),
            BSource = new VirtualWidePin(8, clock),
            BAddress = new VirtualWidePin(addrBits, clock),
            CValid = new VirtualBitPin(clock),
            CReady = new VirtualBitPin(clock),
            COpcode = new VirtualWidePin(3, clock),
            CParam = new VirtualWidePin(3, clock),
            CSize = new VirtualWidePin(4, clock),
            CSource = new VirtualWidePin(8, clock),
            CAddress = new VirtualWidePin(addrBits, clock),
            CData = new VirtualWidePin(dataBits, clock),
            EValid = new VirtualBitPin(clock),
            EReady = new VirtualBitPin(clock),
            ESink = new VirtualWidePin(8, clock)
        };
    }
}

/// <summary>Cached TileLink-C agent driving <c>Acquire</c>/<c>Release</c>/<c>GrantAck</c> and automatically servicing Channel B <c>Probe</c> requests on Channel C.</summary>
public sealed class TileLinkCMaster : IDisposable
{
    readonly TileLinkCBus bus;
    readonly CancellationTokenSource cts = new();
    readonly Task probeWorker;
    readonly SemaphoreSlim adMutex = new(1, 1);

    /// <summary>Creates a TileLink-C coherent master agent bound to <paramref name="bus"/>.</summary>
    public TileLinkCMaster(TileLinkCBus bus, uint sourceId = 0)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        SourceId = sourceId;
        this.bus.AValid.Write(false);
        this.bus.DReady.Write(false);
        this.bus.BReady.Write(true);
        this.bus.CValid.Write(false);
        this.bus.EValid.Write(false);
        probeWorker = RunProbeLoopAsync(cts.Token);
    }

    /// <summary>Channel A/C source identifier.</summary>
    public uint SourceId { get; }

    /// <summary>Current tracked permission level per block base address.</summary>
    public Dictionary<ulong, TileLinkCapPermissions> BlockPermissions { get; } = [];

    /// <summary>Optional dirty cache-line provider invoked when a probe evicts or downgrades dirty data.</summary>
    public Func<ulong, byte[]?>? GetDirtyBlock { get; set; }

    /// <summary>Total Channel B probes serviced.</summary>
    public int ProbesServiced { get; private set; }

    /// <summary>Acquires block data and/or permissions (<c>AcquireBlock</c>/<c>AcquirePerm</c>), awaits <c>Grant</c>/<c>GrantData</c>, and sends Channel E <c>GrantAck</c>.</summary>
    public async Task<(TileLinkCapPermissions Granted, byte[]? Data)> AcquireAsync(
        ulong blockAddress,
        byte log2BlockBytes,
        TileLinkGrowPermissions grow,
        bool requestData = true,
        CancellationToken ct = default)
    {
        await adMutex.WaitAsync(ct);
        try
        {
            int wBytes = bus.DataWidthBytes;
            int totalBytes = 1 << log2BlockBytes;
            int beats = Math.Max(1, totalBytes / wBytes);

            bus.AOpcode.WriteUInt64((ulong)(requestData ? TileLinkFullAOpcode.AcquireBlock : TileLinkFullAOpcode.AcquirePerm));
            bus.AParam.WriteUInt64((ulong)grow);
            bus.ASize.WriteUInt64(log2BlockBytes);
            bus.ASource.WriteUInt64(SourceId);
            bus.AAddress.WriteUInt64(blockAddress);
            bus.AMask.WriteUInt64(wBytes >= 64 ? ulong.MaxValue : (1UL << wBytes) - 1UL);
            bus.AData.WriteUInt64(0);
            bus.AValid.Write(true);
            while (true)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                if (!bus.IsInReset && bus.AReady.Read()) break;
            }
            bus.AValid.Write(false);

            TileLinkCapPermissions cap = TileLinkCapPermissions.ToN;
            byte[]? block = null;
            uint sink = 0;

            bus.DReady.Write(true);
            int expectedBeats = requestData ? beats : 1;
            for (int b = 0; b < expectedBeats; b++)
            {
                while (true)
                {
                    await bus.Clock.RisingEdgeAsync(ct);
                    if (!bus.IsInReset && bus.DValid.Read()) break;
                }
                var dop = (TileLinkFullDOpcode)(byte)bus.DOpcode.ReadUInt64();
                cap = (TileLinkCapPermissions)(byte)bus.DParam.ReadUInt64();
                sink = (uint)bus.DSink.ReadUInt64();
                if (dop == TileLinkFullDOpcode.GrantData)
                {
                    block ??= new byte[totalBytes];
                    byte[] beatBuf = new byte[wBytes];
                    bus.DData.ReadBytes(beatBuf);
                    Array.Copy(beatBuf, 0, block, b * wBytes, Math.Min(wBytes, totalBytes - b * wBytes));
                }
                else
                {
                    break;
                }
            }
            bus.DReady.Write(false);

            BlockPermissions[blockAddress] = cap;

            // Acknowledge grant on Channel E
            bus.ESink.WriteUInt64(sink);
            bus.EValid.Write(true);
            while (true)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                if (!bus.IsInReset && bus.EReady.Read()) break;
            }
            bus.EValid.Write(false);

            return (cap, block);
        }
        finally { adMutex.Release(); }
    }

    /// <summary>Voluntarily releases permissions (<c>Release</c>) or dirty data (<c>ReleaseData</c>) on Channel C and awaits <c>ReleaseAck</c>.</summary>
    public async Task ReleaseAsync(ulong blockAddress, byte log2BlockBytes, TileLinkShrinkPermissions prune, byte[]? dirtyData = null, CancellationToken ct = default)
    {
        await adMutex.WaitAsync(ct);
        try
        {
            await SendCAsync(
                dirtyData is not null ? TileLinkCOpcode.ReleaseData : TileLinkCOpcode.Release,
                prune, log2BlockBytes, blockAddress, dirtyData, ct);

            bus.DReady.Write(true);
            while (true)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                if (!bus.IsInReset && bus.DValid.Read() && (TileLinkFullDOpcode)(byte)bus.DOpcode.ReadUInt64() == TileLinkFullDOpcode.ReleaseAck)
                    break;
            }
            bus.DReady.Write(false);

            BlockPermissions[blockAddress] = prune switch
            {
                TileLinkShrinkPermissions.TtoB => TileLinkCapPermissions.ToB,
                TileLinkShrinkPermissions.TtoN or TileLinkShrinkPermissions.BtoN => TileLinkCapPermissions.ToN,
                _ => TileLinkCapPermissions.ToN
            };
        }
        finally { adMutex.Release(); }
    }

    async Task SendCAsync(TileLinkCOpcode op, TileLinkShrinkPermissions param, byte log2Size, ulong addr, byte[]? data, CancellationToken ct)
    {
        int wBytes = bus.DataWidthBytes;
        int totalBytes = 1 << log2Size;
        int beats = data is not null ? Math.Max(1, totalBytes / wBytes) : 1;
        for (int b = 0; b < beats; b++)
        {
            bus.COpcode.WriteUInt64((ulong)op);
            bus.CParam.WriteUInt64((ulong)param);
            bus.CSize.WriteUInt64(log2Size);
            bus.CSource.WriteUInt64(SourceId);
            bus.CAddress.WriteUInt64(addr);
            if (data is not null)
                bus.CData.WriteBytes(data.AsSpan(b * wBytes, Math.Min(wBytes, data.Length - b * wBytes)));
            else
                bus.CData.WriteUInt64(0);
            bus.CCorrupt?.Write(false);
            bus.CValid.Write(true);
            while (true)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                if (!bus.IsInReset && bus.CReady.Read()) break;
            }
            bus.CValid.Write(false);
        }
    }

    async Task RunProbeLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await bus.Clock.RisingEdgeAsync(ct);
                if (bus.IsInReset || !bus.BValid.Read()) continue;
                var bCap = (TileLinkCapPermissions)(byte)bus.BParam.ReadUInt64();
                byte bSize = (byte)bus.BSize.ReadUInt64();
                ulong addr = bus.BAddress.ReadUInt64();

                BlockPermissions.TryGetValue(addr, out var current);
                var shrink = (current, bCap) switch
                {
                    (TileLinkCapPermissions.ToT, TileLinkCapPermissions.ToB) => TileLinkShrinkPermissions.TtoB,
                    (TileLinkCapPermissions.ToT, TileLinkCapPermissions.ToN) => TileLinkShrinkPermissions.TtoN,
                    (TileLinkCapPermissions.ToB, TileLinkCapPermissions.ToN) => TileLinkShrinkPermissions.BtoN,
                    (TileLinkCapPermissions.ToT, TileLinkCapPermissions.ToT) => TileLinkShrinkPermissions.TtoT,
                    (TileLinkCapPermissions.ToB, TileLinkCapPermissions.ToB) => TileLinkShrinkPermissions.BtoB,
                    _ => TileLinkShrinkPermissions.NtoN
                };
                byte[]? dirty = GetDirtyBlock?.Invoke(addr);
                var cop = dirty is not null ? TileLinkCOpcode.ProbeAckData : TileLinkCOpcode.ProbeAck;
                await SendCAsync(cop, shrink, bSize, addr, dirty, ct);
                BlockPermissions[addr] = bCap;
                ProbesServiced++;
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}

/// <summary>Memory-and-directory TileLink-C coherence slave handling <c>Acquire</c>, <c>Grant</c>/<c>GrantData</c>, <c>GrantAck</c>, <c>Probe</c>, and <c>Release</c>/<c>ReleaseData</c>.</summary>
public sealed class TileLinkCSlave : IDisposable
{
    readonly TileLinkCBus bus;
    readonly CancellationTokenSource cts = new();
    readonly Task workerTask;
    uint nextSink;

    /// <summary>Creates and starts a TileLink-C directory slave backed by <paramref name="size"/> bytes.</summary>
    public TileLinkCSlave(TileLinkCBus bus, int size = 64 * 1024)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        Memory = new MemoryRegion(size);
        this.bus.AReady.Write(false);
        this.bus.DValid.Write(false);
        this.bus.BValid.Write(false);
        this.bus.CReady.Write(true);
        this.bus.EReady.Write(true);
        workerTask = RunAsync(cts.Token);
    }

    /// <summary>Backing coherent RAM.</summary>
    public MemoryRegion Memory { get; }

    /// <summary>Directory permission tracking per block address.</summary>
    public Dictionary<ulong, TileLinkCapPermissions> Directory { get; } = [];

    /// <summary>Issues a Channel B <c>ProbeBlock</c>/<c>ProbePerm</c> to source <paramref name="sourceId"/> and awaits Channel C <c>ProbeAck</c>/<c>ProbeAckData</c>.</summary>
    public async Task<TileLinkShrinkPermissions> ProbeAsync(
        ulong blockAddress,
        byte log2BlockBytes,
        TileLinkCapPermissions capTo,
        uint sourceId = 0,
        bool probeData = true,
        CancellationToken ct = default)
    {
        int wBytes = bus.DataWidthBytes;
        int totalBytes = 1 << log2BlockBytes;

        bus.BOpcode.WriteUInt64((ulong)(probeData ? TileLinkBOpcode.ProbeBlock : TileLinkBOpcode.ProbePerm));
        bus.BParam.WriteUInt64((ulong)capTo);
        bus.BSize.WriteUInt64(log2BlockBytes);
        bus.BSource.WriteUInt64(sourceId);
        bus.BAddress.WriteUInt64(blockAddress);
        bus.BValid.Write(true);
        while (true)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (!bus.IsInReset && bus.BReady.Read()) break;
        }
        bus.BValid.Write(false);

        int beatOffset = 0;
        TileLinkShrinkPermissions ackParam = TileLinkShrinkPermissions.NtoN;
        while (true)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (bus.IsInReset || !bus.CValid.Read()) continue;
            var cop = (TileLinkCOpcode)(byte)bus.COpcode.ReadUInt64();
            ackParam = (TileLinkShrinkPermissions)(byte)bus.CParam.ReadUInt64();
            if (cop == TileLinkCOpcode.ProbeAckData)
            {
                byte[] buf = new byte[wBytes];
                bus.CData.ReadBytes(buf);
                int copy = Math.Min(wBytes, totalBytes - beatOffset);
                Array.Copy(buf, 0, Memory.Buffer, (int)((blockAddress + (ulong)beatOffset) % (ulong)Memory.Size), copy);
                beatOffset += wBytes;
                if (beatOffset < totalBytes) continue;
            }
            if (cop is TileLinkCOpcode.ProbeAck or TileLinkCOpcode.ProbeAckData) break;
        }
        Directory[blockAddress] = capTo;
        return ackParam;
    }

    async Task SendDBeatAsync(TileLinkFullDOpcode op, byte param, byte size, uint source, uint sink, byte[] data, CancellationToken ct)
    {
        bus.DOpcode.WriteUInt64((ulong)op);
        bus.DParam.WriteUInt64(param);
        bus.DSize.WriteUInt64(size);
        bus.DSource.WriteUInt64(source);
        bus.DSink.WriteUInt64(sink);
        bus.DData.WriteBytes(data);
        bus.DValid.Write(true);
        while (true)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (!bus.IsInReset && bus.DReady.Read()) break;
        }
        bus.DValid.Write(false);
    }

    async Task RunAsync(CancellationToken ct)
    {
        int wBytes = bus.DataWidthBytes;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                bus.AReady.Write(true);
                bus.CReady.Write(true);
                await bus.Clock.RisingEdgeAsync(ct);
                if (bus.IsInReset) continue;

                if (bus.CValid.Read())
                {
                    var cop = (TileLinkCOpcode)(byte)bus.COpcode.ReadUInt64();
                    if (cop is TileLinkCOpcode.Release or TileLinkCOpcode.ReleaseData)
                    {
                        byte size = (byte)bus.CSize.ReadUInt64();
                        uint src = (uint)bus.CSource.ReadUInt64();
                        ulong addr = bus.CAddress.ReadUInt64();
                        int totalBytes = 1 << size;
                        int beats = cop == TileLinkCOpcode.ReleaseData ? Math.Max(1, totalBytes / wBytes) : 1;
                        for (int b = 0; b < beats; b++)
                        {
                            if (b > 0)
                            {
                                while (!bus.CValid.Read()) await bus.Clock.RisingEdgeAsync(ct);
                            }
                            if (cop == TileLinkCOpcode.ReleaseData)
                            {
                                byte[] buf = new byte[wBytes];
                                bus.CData.ReadBytes(buf);
                                Array.Copy(buf, 0, Memory.Buffer, (int)((addr + (ulong)(b * wBytes)) % (ulong)Memory.Size), Math.Min(wBytes, totalBytes - b * wBytes));
                            }
                        }
                        Directory[addr] = TileLinkCapPermissions.ToN;
                        await SendDBeatAsync(TileLinkFullDOpcode.ReleaseAck, 0, size, src, 0, new byte[wBytes], ct);
                    }
                    continue;
                }

                if (!bus.AValid.Read()) continue;
                var op = (TileLinkFullAOpcode)(byte)bus.AOpcode.ReadUInt64();
                byte param = (byte)bus.AParam.ReadUInt64();
                byte aSize = (byte)bus.ASize.ReadUInt64();
                uint aSource = (uint)bus.ASource.ReadUInt64();
                ulong aAddr = bus.AAddress.ReadUInt64();
                bus.AReady.Write(false);

                if (op is TileLinkFullAOpcode.AcquireBlock or TileLinkFullAOpcode.AcquirePerm)
                {
                    var grow = (TileLinkGrowPermissions)param;
                    var granted = grow == TileLinkGrowPermissions.NtoB ? TileLinkCapPermissions.ToB : TileLinkCapPermissions.ToT;
                    uint sink = nextSink++;
                    int totalBytes = 1 << aSize;
                    if (op == TileLinkFullAOpcode.AcquireBlock)
                    {
                        int beats = Math.Max(1, totalBytes / wBytes);
                        for (int b = 0; b < beats; b++)
                        {
                            byte[] resp = new byte[wBytes];
                            Array.Copy(Memory.Buffer, (int)((aAddr + (ulong)(b * wBytes)) % (ulong)Memory.Size), resp, 0, Math.Min(wBytes, totalBytes - b * wBytes));
                            await SendDBeatAsync(TileLinkFullDOpcode.GrantData, (byte)granted, aSize, aSource, sink, resp, ct);
                        }
                    }
                    else
                    {
                        await SendDBeatAsync(TileLinkFullDOpcode.Grant, (byte)granted, aSize, aSource, sink, new byte[wBytes], ct);
                    }

                    // Await GrantAck on Channel E
                    while (true)
                    {
                        await bus.Clock.RisingEdgeAsync(ct);
                        if (!bus.IsInReset && bus.EValid.Read() && (uint)bus.ESink.ReadUInt64() == sink) break;
                    }
                    Directory[aAddr] = granted;
                }
                else if (op == TileLinkFullAOpcode.Get)
                {
                    int totalBytes = 1 << aSize;
                    int beats = Math.Max(1, totalBytes / wBytes);
                    for (int b = 0; b < beats; b++)
                    {
                        byte[] resp = new byte[wBytes];
                        Array.Copy(Memory.Buffer, (int)((aAddr + (ulong)(b * wBytes)) % (ulong)Memory.Size), resp, 0, Math.Min(wBytes, totalBytes - b * wBytes));
                        await SendDBeatAsync(TileLinkFullDOpcode.AccessAckData, 0, aSize, aSource, 0, resp, ct);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <inheritdoc />
    public void Dispose() => cts.Cancel();
}
