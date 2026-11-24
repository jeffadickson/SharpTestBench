using System.Buffers.Binary;

namespace SharpTestBench.Protocols;

/// <summary>TileLink Uncached Lightweight (TL-UL) Channel A opcode encoding.</summary>
public enum TileLinkAOpcode : byte
{
    /// <summary>PutFullData (opcode 0).</summary>
    PutFullData = 0,
    /// <summary>PutPartialData (opcode 1).</summary>
    PutPartialData = 1,
    /// <summary>Get (opcode 4).</summary>
    Get = 4
}

/// <summary>TileLink Uncached Lightweight (TL-UL) Channel D opcode encoding.</summary>
public enum TileLinkDOpcode : byte
{
    /// <summary>AccessAck (opcode 0).</summary>
    AccessAck = 0,
    /// <summary>AccessAckData (opcode 1).</summary>
    AccessAckData = 1
}

/// <summary>3-bit width descriptor for TileLink opcodes and size fields.</summary>
public readonly struct TileLinkOpcodeWidth : IWidth
{
    /// <summary>Bit width (3).</summary>
    public static int Bits => 3;
}

/// <summary>Compile-time width-checked TileLink-UL Channel A and D bus bundle.</summary>
/// <typeparam name="TAddr">Address width.</typeparam>
/// <typeparam name="TData">Data width (multiple of 8 bits).</typeparam>
/// <typeparam name="TMask">Byte mask width (<c>TData / 8</c>).</typeparam>
/// <typeparam name="TSource">Source ID width.</typeparam>
public sealed class TileLinkULBus<TAddr, TData, TMask, TSource>
    where TAddr : struct, IWidth
    where TData : struct, IWidth
    where TMask : struct, IWidth
    where TSource : struct, IWidth
{
    /// <summary>Validates that <typeparamref name="TMask"/> equals <c>TData / 8</c>.</summary>
    public TileLinkULBus()
    {
        if (TData.Bits % 8 != 0 || TMask.Bits != TData.Bits / 8)
            throw new ArgumentException($"TMask width ({TMask.Bits}) must equal TData/8 ({TData.Bits / 8}).");
    }

    /// <summary>Shared TileLink clock.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Channel A opcode.</summary>
    public required IVectorPin<TileLinkOpcodeWidth> AOpcode { get; init; }
    /// <summary>Channel A source ID.</summary>
    public required IVectorPin<TSource> ASource { get; init; }
    /// <summary>Channel A address.</summary>
    public required IVectorPin<TAddr> AAddress { get; init; }
    /// <summary>Channel A byte lane mask.</summary>
    public required IVectorPin<TMask> AMask { get; init; }
    /// <summary>Channel A write data.</summary>
    public required IVectorPin<TData> AData { get; init; }
    /// <summary>Channel A valid.</summary>
    public required IBitPin AValid { get; init; }
    /// <summary>Channel A ready.</summary>
    public required IBitPin AReady { get; init; }

    /// <summary>Channel D opcode.</summary>
    public required IVectorPin<TileLinkOpcodeWidth> DOpcode { get; init; }
    /// <summary>Channel D source ID.</summary>
    public required IVectorPin<TSource> DSource { get; init; }
    /// <summary>Channel D read data.</summary>
    public required IVectorPin<TData> DData { get; init; }
    /// <summary>Channel D denied/error flag.</summary>
    public required IBitPin DDenied { get; init; }
    /// <summary>Channel D valid.</summary>
    public required IBitPin DValid { get; init; }
    /// <summary>Channel D ready.</summary>
    public required IBitPin DReady { get; init; }
}

/// <summary>TileLink-UL Channel D response summary.</summary>
/// <param name="Opcode">Response opcode (<see cref="TileLinkDOpcode.AccessAck"/> or <see cref="TileLinkDOpcode.AccessAckData"/>).</param>
/// <param name="Source">Echoed source ID.</param>
/// <param name="Data">Returned read data word (0 for writes).</param>
/// <param name="Denied">Whether the slave denied the access.</param>
public readonly record struct TileLinkResponse(TileLinkDOpcode Opcode, ulong Source, ulong Data, bool Denied);

/// <summary>TileLink-UL master BFM supporting <c>Get</c>, <c>PutFullData</c>, and <c>PutPartialData</c>.</summary>
public sealed class TileLinkULMaster<TAddr, TData, TMask, TSource>
    where TAddr : struct, IWidth
    where TData : struct, IWidth
    where TMask : struct, IWidth
    where TSource : struct, IWidth
{
    readonly TileLinkULBus<TAddr, TData, TMask, TSource> bus;
    readonly ulong fullMask = TMask.Bits >= 64 ? ulong.MaxValue : (1UL << TMask.Bits) - 1UL;

    /// <summary>Creates a TileLink-UL master bound to <paramref name="bus"/>.</summary>
    public TileLinkULMaster(TileLinkULBus<TAddr, TData, TMask, TSource> bus) =>
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));

    /// <summary>Issues a TileLink-UL <c>PutFullData</c> or <c>PutPartialData</c> write and awaits <c>AccessAck</c>.</summary>
    public Task<TileLinkResponse> PutAsync(ulong address, ulong data, ulong source = 0, ulong? byteMask = null, CancellationToken ct = default)
    {
        ulong mask = byteMask ?? fullMask;
        var op = mask == fullMask ? TileLinkAOpcode.PutFullData : TileLinkAOpcode.PutPartialData;
        return TransactAsync(op, address, data, mask, source, ct);
    }

    /// <summary>Issues a TileLink-UL <c>Get</c> read and awaits <c>AccessAckData</c>.</summary>
    public Task<TileLinkResponse> GetAsync(ulong address, ulong source = 0, ulong? byteMask = null, CancellationToken ct = default) =>
        TransactAsync(TileLinkAOpcode.Get, address, 0UL, byteMask ?? fullMask, source, ct);

    async Task<TileLinkResponse> TransactAsync(TileLinkAOpcode op, ulong addr, ulong data, ulong mask, ulong source, CancellationToken ct)
    {
        bus.AOpcode.Write(new UInt<TileLinkOpcodeWidth>((ulong)op));
        bus.ASource.Write(new UInt<TSource>(source));
        bus.AAddress.Write(new UInt<TAddr>(addr));
        bus.AMask.Write(new UInt<TMask>(mask));
        bus.AData.Write(new UInt<TData>(data));
        bus.AValid.Write(true);

        while (true)
        {
            await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
            if (bus.AReady.Read()) break;
        }
        bus.AValid.Write(false);

        bus.DReady.Write(true);
        try
        {
            while (true)
            {
                await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                if (bus.DValid.Read())
                {
                    return new TileLinkResponse(
                        (TileLinkDOpcode)(byte)(ulong)bus.DOpcode.Read().Value,
                        (ulong)bus.DSource.Read().Value,
                        (ulong)bus.DData.Read().Value,
                        bus.DDenied.Read());
                }
            }
        }
        finally
        {
            bus.DReady.Write(false);
        }
    }
}

/// <summary>TileLink-UL sparse byte-addressed slave memory responder.</summary>
public sealed class TileLinkULSlave<TAddr, TData, TMask, TSource>
    where TAddr : struct, IWidth
    where TData : struct, IWidth
    where TMask : struct, IWidth
    where TSource : struct, IWidth
{
    readonly TileLinkULBus<TAddr, TData, TMask, TSource> bus;
    readonly Dictionary<ulong, byte> mem = [];
    readonly int busBytes = TMask.Bits;

    /// <summary>Creates a TileLink-UL slave memory responder bound to <paramref name="bus"/>.</summary>
    public TileLinkULSlave(TileLinkULBus<TAddr, TData, TMask, TSource> bus) =>
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));

    /// <summary>Serves TileLink-UL Channel A requests and emits Channel D responses until cancelled.</summary>
    public async Task ServeAsync(CancellationToken ct)
    {
        bus.AReady.Write(true);
        bus.DValid.Write(false);
        while (!ct.IsCancellationRequested)
        {
            await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
            if (!bus.AValid.Read()) continue;

            var op = (TileLinkAOpcode)(byte)(ulong)bus.AOpcode.Read().Value;
            ulong src = (ulong)bus.ASource.Read().Value;
            ulong addr = (ulong)bus.AAddress.Read().Value;
            ulong mask = (ulong)bus.AMask.Read().Value;
            ulong data = (ulong)bus.AData.Read().Value;
            ulong aligned = (addr / (ulong)busBytes) * (ulong)busBytes;

            ulong rdata = 0;
            TileLinkDOpcode dop;
            if (op is TileLinkAOpcode.PutFullData or TileLinkAOpcode.PutPartialData)
            {
                for (int i = 0; i < busBytes; i++)
                    if (((mask >> i) & 1UL) != 0) mem[aligned + (ulong)i] = (byte)((data >> (i * 8)) & 0xFFUL);
                dop = TileLinkDOpcode.AccessAck;
            }
            else
            {
                for (int i = 0; i < busBytes; i++)
                    if (mem.TryGetValue(aligned + (ulong)i, out byte b)) rdata |= ((ulong)b) << (i * 8);
                dop = TileLinkDOpcode.AccessAckData;
            }

            bus.AReady.Write(false);
            bus.DOpcode.Write(new UInt<TileLinkOpcodeWidth>((ulong)dop));
            bus.DSource.Write(new UInt<TSource>(src));
            bus.DData.Write(new UInt<TData>(rdata));
            bus.DDenied.Write(false);
            bus.DValid.Write(true);

            while (true)
            {
                await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                if (bus.DReady.Read()) break;
            }
            bus.DValid.Write(false);
            bus.AReady.Write(true);
        }
    }
}

/// <summary>IEEE 802.3 Ethernet II MAC frame builder, parser, and CRC-32 FCS validator for MII/RGMII/GMII VIPs.</summary>
public sealed class EthernetFrame
{
    static readonly uint[] Crc32Table = BuildCrc32Table();

    /// <summary>6-byte destination MAC address.</summary>
    public byte[] DestinationMac { get; }

    /// <summary>6-byte source MAC address.</summary>
    public byte[] SourceMac { get; }

    /// <summary>2-byte EtherType (big-endian on wire, e.g., <c>0x0800</c> IPv4).</summary>
    public ushort EtherType { get; }

    /// <summary>Payload bytes (padded to 46 bytes minimum on wire per IEEE 802.3).</summary>
    public byte[] Payload { get; }

    /// <summary>Creates an Ethernet II frame.</summary>
    public EthernetFrame(byte[] destinationMac, byte[] sourceMac, ushort etherType, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(destinationMac);
        ArgumentNullException.ThrowIfNull(sourceMac);
        ArgumentNullException.ThrowIfNull(payload);
        if (destinationMac.Length != 6 || sourceMac.Length != 6)
            throw new ArgumentException("MAC addresses must be exactly 6 bytes.");
        DestinationMac = (byte[])destinationMac.Clone();
        SourceMac = (byte[])sourceMac.Clone();
        EtherType = etherType;
        Payload = (byte[])payload.Clone();
    }

    /// <summary>Computes the standard IEEE 802.3 reflected CRC-32 FCS over <paramref name="frameWithoutFcs"/>.</summary>
    public static uint ComputeCrc32(ReadOnlySpan<byte> frameWithoutFcs)
    {
        uint crc = 0xFFFFFFFFU;
        foreach (byte b in frameWithoutFcs)
            crc = (crc >> 8) ^ Crc32Table[(crc ^ b) & 0xFFU];
        return ~crc;
    }

    /// <summary>Serializes the frame to wire bytes with optional 7-byte preamble + SFD (<c>0xD5</c>) and 4-byte CRC-32 FCS.</summary>
    public byte[] ToWireBytes(bool includePreambleAndSfd = true)
    {
        int paddedPayloadLen = Math.Max(46, Payload.Length);
        int bodyLen = 6 + 6 + 2 + paddedPayloadLen;
        int prefixLen = includePreambleAndSfd ? 8 : 0;
        var buf = new byte[prefixLen + bodyLen + 4];
        if (includePreambleAndSfd)
        {
            for (int i = 0; i < 7; i++) buf[i] = 0x55;
            buf[7] = 0xD5;
        }
        DestinationMac.CopyTo(buf, prefixLen);
        SourceMac.CopyTo(buf, prefixLen + 6);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(prefixLen + 12, 2), EtherType);
        Payload.CopyTo(buf, prefixLen + 14);
        uint fcs = ComputeCrc32(buf.AsSpan(prefixLen, bodyLen));
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(prefixLen + bodyLen, 4), fcs);
        return buf;
    }

    /// <summary>Parses wire bytes (with or without preamble+SFD) and validates the trailing 4-byte IEEE 802.3 CRC-32 FCS.</summary>
    public static EthernetFrame FromWireBytes(ReadOnlySpan<byte> wireBytes)
    {
        int offset = 0;
        if (wireBytes.Length >= 8 && wireBytes[0] == 0x55 && wireBytes[7] == 0xD5)
            offset = 8;
        if (wireBytes.Length - offset < 64)
            throw new InvalidDataException($"Runt Ethernet frame ({wireBytes.Length - offset} bytes, minimum 64).");

        var body = wireBytes.Slice(offset, wireBytes.Length - offset - 4);
        uint expectedFcs = ComputeCrc32(body);
        uint actualFcs = BinaryPrimitives.ReadUInt32LittleEndian(wireBytes.Slice(wireBytes.Length - 4, 4));
        if (expectedFcs != actualFcs)
            throw new InvalidDataException($"Ethernet FCS mismatch: expected 0x{expectedFcs:X8}, observed 0x{actualFcs:X8}.");

        byte[] dst = body.Slice(0, 6).ToArray();
        byte[] src = body.Slice(6, 6).ToArray();
        ushort etherType = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(12, 2));
        byte[] payload = body.Slice(14).ToArray();
        return new EthernetFrame(dst, src, etherType, payload);
    }

    static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1U) != 0 ? (0xEDB88320U ^ (c >> 1)) : (c >> 1);
            table[i] = c;
        }
        return table;
    }
}
