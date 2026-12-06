using System.Buffers.Binary;

namespace SharpTestBench.Protocols.Pcie;

/// <summary>PCI Express Bus/Device/Function (BDF) identifier.</summary>
public readonly record struct PcieId : IComparable<PcieId>
{
    /// <summary>PCIe bus number (0..255).</summary>
    public byte Bus { get; }
    /// <summary>PCIe device number (0..31).</summary>
    public byte Device { get; }
    /// <summary>PCIe function number (0..7).</summary>
    public byte Function { get; }

    /// <summary>Creates a validated PCIe Bus/Device/Function identifier.</summary>
    public PcieId(byte bus, byte device, byte function)
    {
        if (device > 31) throw new ArgumentOutOfRangeException(nameof(device), "PCIe device number must be 0..31.");
        if (function > 7) throw new ArgumentOutOfRangeException(nameof(function), "PCIe function number must be 0..7.");
        Bus = bus;
        Device = device;
        Function = function;
    }

    /// <summary>16-bit packed BDF requester/completer ID.</summary>
    public ushort Bdf => (ushort)((Bus << 8) | (Device << 3) | Function);

    /// <summary>Unpacks a 16-bit BDF identifier.</summary>
    public static PcieId FromBdf(ushort bdf) => new((byte)(bdf >> 8), (byte)((bdf >> 3) & 0x1F), (byte)(bdf & 0x07));

    /// <inheritdoc />
    public int CompareTo(PcieId other) => Bdf.CompareTo(other.Bdf);

    /// <summary>Formats as <c>bb:dd.f</c>.</summary>
    public override string ToString() => $"{Bus:X2}:{Device:X2}.{Function}";
}

/// <summary>PCI Express link generation speed.</summary>
public enum PcieSpeed : byte
{
    /// <summary>PCIe Gen 1 (2.5 GT/s).</summary>
    Gen1 = 1,
    /// <summary>PCIe Gen 2 (5.0 GT/s).</summary>
    Gen2 = 2,
    /// <summary>PCIe Gen 3 (8.0 GT/s).</summary>
    Gen3 = 3,
    /// <summary>PCIe Gen 4 (16.0 GT/s).</summary>
    Gen4 = 4,
    /// <summary>PCIe Gen 5 (32.0 GT/s).</summary>
    Gen5 = 5
}

/// <summary>PCI Express link lane width.</summary>
public enum PcieWidth : byte
{
    /// <summary>x1 lane link.</summary>
    X1 = 1,
    /// <summary>x2 lane link.</summary>
    X2 = 2,
    /// <summary>x4 lane link.</summary>
    X4 = 4,
    /// <summary>x8 lane link.</summary>
    X8 = 8,
    /// <summary>x16 lane link.</summary>
    X16 = 16
}

/// <summary>PCI Express Transaction Layer Packet Fmt/Type header byte encoding.</summary>
public enum TlpType : byte
{
    /// <summary>32-bit Memory Read Request (3DW header, no data).</summary>
    MRd32 = 0x00,
    /// <summary>64-bit Memory Read Request (4DW header, no data).</summary>
    MRd64 = 0x20,
    /// <summary>32-bit Memory Read Request-Locked.</summary>
    MRdLk32 = 0x01,
    /// <summary>64-bit Memory Read Request-Locked.</summary>
    MRdLk64 = 0x21,
    /// <summary>32-bit Memory Write Request (3DW header, with data).</summary>
    MWr32 = 0x40,
    /// <summary>64-bit Memory Write Request (4DW header, with data).</summary>
    MWr64 = 0x60,
    /// <summary>I/O Read Request.</summary>
    IoRd = 0x02,
    /// <summary>I/O Write Request.</summary>
    IoWr = 0x42,
    /// <summary>Configuration Read Type 0.</summary>
    CfgRd0 = 0x04,
    /// <summary>Configuration Write Type 0.</summary>
    CfgWr0 = 0x44,
    /// <summary>Configuration Read Type 1.</summary>
    CfgRd1 = 0x05,
    /// <summary>Configuration Write Type 1.</summary>
    CfgWr1 = 0x45,
    /// <summary>Message Request without data (4DW header).</summary>
    Msg = 0x30,
    /// <summary>Message Request with data (4DW header).</summary>
    MsgD = 0x70,
    /// <summary>Completion without data.</summary>
    Cpl = 0x0A,
    /// <summary>Completion with data.</summary>
    CplD = 0x4A,
    /// <summary>Completion for Locked Memory Read without data.</summary>
    CplLk = 0x0B,
    /// <summary>Completion for Locked Memory Read with data.</summary>
    CplDLk = 0x4B,
    /// <summary>32-bit Fetch and Add AtomicOp.</summary>
    FetchAdd32 = 0x4C,
    /// <summary>64-bit Fetch and Add AtomicOp.</summary>
    FetchAdd64 = 0x6C,
    /// <summary>32-bit Unconditional Swap AtomicOp.</summary>
    Swap32 = 0x4D,
    /// <summary>64-bit Unconditional Swap AtomicOp.</summary>
    Swap64 = 0x6D,
    /// <summary>32-bit Compare and Swap AtomicOp.</summary>
    Cas32 = 0x4E,
    /// <summary>64-bit Compare and Swap AtomicOp.</summary>
    Cas64 = 0x6E
}

/// <summary>PCIe Completion status encoding.</summary>
public enum TlpCompletionStatus : byte
{
    /// <summary>Successful Completion (SC = 000b).</summary>
    SuccessfulCompletion = 0,
    /// <summary>Unsupported Request (UR = 001b).</summary>
    UnsupportedRequest = 1,
    /// <summary>Configuration Request Retry Status (CRS = 010b).</summary>
    ConfigRequestRetryStatus = 2,
    /// <summary>Completer Abort (CA = 100b).</summary>
    CompleterAbort = 4
}

/// <summary>PCIe TLP attribute flags.</summary>
[Flags]
public enum TlpAttributes : byte
{
    /// <summary>Default ordering and snooping.</summary>
    None = 0,
    /// <summary>No Snoop attribute (bit 0).</summary>
    NoSnoop = 1,
    /// <summary>Relaxed Ordering attribute (bit 1).</summary>
    RelaxedOrdering = 2,
    /// <summary>ID-Based Ordering attribute (bit 2).</summary>
    IdBasedOrdering = 4
}

/// <summary>PCI Express Transaction Layer Packet (TLP) supporting 3DW/4DW headers, ECRC-32, byte enables, and completion splitting.</summary>
public sealed class Tlp
{
    static readonly uint[] Crc32Table = BuildCrc32Table();

    /// <summary>TLP Format/Type encoding.</summary>
    public TlpType FmtType { get; set; }
    /// <summary>Traffic Class (0..7).</summary>
    public byte Tc { get; set; }
    /// <summary>TLP Attributes (No-Snoop, Relaxed Ordering, IDO).</summary>
    public TlpAttributes Attr { get; set; }
    /// <summary>TLP Digest (ECRC) present flag.</summary>
    public bool Td { get; set; }
    /// <summary>Error/Poisoned flag.</summary>
    public bool Ep { get; set; }
    /// <summary>Address Type (0=untranslated).</summary>
    public byte At { get; set; }
    /// <summary>Payload length in 32-bit DWs (1..1024 for data TLPs or read request size).</summary>
    public int LengthDwords { get; set; }

    /// <summary>Requester BDF ID.</summary>
    public PcieId RequesterId { get; set; }
    /// <summary>Completer / Target BDF ID.</summary>
    public PcieId CompleterId { get; set; }
    /// <summary>Transaction tag (0..255).</summary>
    public byte Tag { get; set; }
    /// <summary>First DW Byte Enable (4-bit mask).</summary>
    public byte FirstBe { get; set; } = 0xF;
    /// <summary>Last DW Byte Enable (4-bit mask).</summary>
    public byte LastBe { get; set; }
    /// <summary>Byte address for Memory/IO requests (64-bit aligned to DWORD on wire).</summary>
    public ulong Address { get; set; }
    /// <summary>Configuration space DW register index (0..1023).</summary>
    public int RegisterNumber { get; set; }

    /// <summary>Completion status code.</summary>
    public TlpCompletionStatus Status { get; set; }
    /// <summary>Completion remaining byte count.</summary>
    public int ByteCount { get; set; }
    /// <summary>Completion lower 7 bits of starting byte address.</summary>
    public byte LowerAddress { get; set; }
    /// <summary>Message code (for Msg/MsgD TLPs).</summary>
    public byte MessageCode { get; set; }
    /// <summary>Message vendor/routing DWs 2..3 (for Msg/MsgD TLPs).</summary>
    public ulong MessageHeaderData { get; set; }

    /// <summary>32-bit payload DWs (little-endian byte order per DW).</summary>
    public uint[] Data { get; set; } = [];

    /// <summary>True when this TLP carries a data payload (<c>Fmt[1] == 1</c>).</summary>
    public bool HasData => ((byte)FmtType & 0x40) != 0;

    /// <summary>True when this TLP uses a 4DW header (<c>Fmt[0] == 1</c>).</summary>
    public bool Is4DwHeader => ((byte)FmtType & 0x20) != 0;

    /// <summary>True for Memory Read/Write/Atomic requests.</summary>
    public bool IsMemory => FmtType is TlpType.MRd32 or TlpType.MRd64 or TlpType.MRdLk32 or TlpType.MRdLk64
        or TlpType.MWr32 or TlpType.MWr64 or TlpType.FetchAdd32 or TlpType.FetchAdd64 or TlpType.Swap32 or TlpType.Swap64
        or TlpType.Cas32 or TlpType.Cas64;

    /// <summary>True for I/O Read/Write requests.</summary>
    public bool IsIo => FmtType is TlpType.IoRd or TlpType.IoWr;

    /// <summary>True for Configuration Type 0/1 requests.</summary>
    public bool IsConfig => FmtType is TlpType.CfgRd0 or TlpType.CfgWr0 or TlpType.CfgRd1 or TlpType.CfgWr1;

    /// <summary>True for Completion TLPs.</summary>
    public bool IsCompletion => FmtType is TlpType.Cpl or TlpType.CplD or TlpType.CplLk or TlpType.CplDLk;

    /// <summary>True for Message TLPs.</summary>
    public bool IsMessage => FmtType is TlpType.Msg or TlpType.MsgD;

    /// <summary>Returns the exact byte offset of the first valid byte within DW0 given <see cref="FirstBe"/>.</summary>
    public int FirstByteOffset()
    {
        if (FirstBe == 0) return 0;
        for (int i = 0; i < 4; i++)
            if (((FirstBe >> i) & 1) != 0) return i;
        return 0;
    }

    /// <summary>Computes the logical byte length of a memory/IO read request from <see cref="LengthDwords"/>, <see cref="FirstBe"/>, and <see cref="LastBe"/>.</summary>
    public int ComputeByteCount()
    {
        if (LengthDwords <= 0) return 0;
        if (LengthDwords == 1)
        {
            if (FirstBe == 0) return 1;
            int first = 0; while (((FirstBe >> first) & 1) == 0) first++;
            int last = 3; while (((FirstBe >> last) & 1) == 0) last--;
            return last - first + 1;
        }
        int startPad = 0; while (startPad < 4 && ((FirstBe >> startPad) & 1) == 0) startPad++;
        int endPad = 0; while (endPad < 4 && ((LastBe >> (3 - endPad)) & 1) == 0) endPad++;
        return LengthDwords * 4 - startPad - endPad;
    }

    /// <summary>Extracts payload bytes respecting <see cref="FirstBe"/> and <see cref="LastBe"/> into a contiguous byte array.</summary>
    public byte[] GetPayloadBytes()
    {
        if (Data.Length == 0) return [];
        byte[] raw = new byte[Data.Length * 4];
        for (int i = 0; i < Data.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(i * 4, 4), Data[i]);
        if (IsCompletion || FirstBe == 0xF && (Data.Length == 1 || LastBe == 0xF))
            return raw;

        int start = 0;
        while (start < 4 && ((FirstBe >> start) & 1) == 0) start++;
        int end = raw.Length;
        byte tailBe = Data.Length == 1 ? FirstBe : LastBe;
        if (tailBe != 0)
        {
            int trim = 0;
            while (trim < 4 && ((tailBe >> (3 - trim)) & 1) == 0) trim++;
            end -= trim;
        }
        return end <= start ? [] : raw[start..end];
    }

    /// <summary>Populates <see cref="Data"/>, <see cref="LengthDwords"/>, <see cref="FirstBe"/>, and <see cref="LastBe"/> from an arbitrary byte span at <paramref name="address"/>.</summary>
    public void SetPayloadBytes(ReadOnlySpan<byte> bytes, ulong address)
    {
        int offset = (int)(address & 3UL);
        if (bytes.IsEmpty)
        {
            Data = [];
            LengthDwords = 1;
            FirstBe = 0;
            LastBe = 0;
            return;
        }
        int totalBytes = offset + bytes.Length;
        int dwords = (totalBytes + 3) / 4;
        byte[] padded = new byte[dwords * 4];
        bytes.CopyTo(padded.AsSpan(offset));

        Data = new uint[dwords];
        for (int i = 0; i < dwords; i++)
            Data[i] = BinaryPrimitives.ReadUInt32LittleEndian(padded.AsSpan(i * 4, 4));
        LengthDwords = dwords;

        byte fbe = 0;
        for (int b = offset; b < Math.Min(4, totalBytes); b++)
            fbe |= (byte)(1 << b);
        FirstBe = fbe;

        if (dwords == 1)
        {
            LastBe = 0;
        }
        else
        {
            int rem = totalBytes - (dwords - 1) * 4;
            byte lbe = 0;
            for (int b = 0; b < rem; b++) lbe |= (byte)(1 << b);
            LastBe = lbe;
        }
    }

    /// <summary>Packs this TLP into PCIe big-endian wire 32-bit DWs with optional ECRC-32 trailer.</summary>
    public uint[] PackDwords(bool appendEcrc = false)
    {
        int hdrCount = Is4DwHeader ? 4 : 3;
        bool emitEcrc = appendEcrc || Td;
        int payloadCount = HasData ? Data.Length : 0;
        var dwords = new uint[hdrCount + payloadCount + (emitEcrc ? 1 : 0)];

        int lenField = LengthDwords == 1024 ? 0 : (LengthDwords & 0x3FF);
        bool attr2 = (Attr & TlpAttributes.IdBasedOrdering) != 0;
        byte attr10 = (byte)((byte)Attr & 0x03);
        uint dw0 = ((uint)(byte)FmtType << 24)
                 | ((uint)(Tc & 0x07) << 20)
                 | (attr2 ? (1U << 18) : 0U)
                 | (emitEcrc ? (1U << 15) : 0U)
                 | (Ep ? (1U << 14) : 0U)
                 | ((uint)(attr10 & 0x03) << 12)
                 | ((uint)(At & 0x03) << 10)
                 | (uint)lenField;
        dwords[0] = dw0;

        if (IsCompletion)
        {
            dwords[1] = ((uint)CompleterId.Bdf << 16)
                      | ((uint)((byte)Status & 0x07) << 13)
                      | (uint)(ByteCount & 0xFFF);
            dwords[2] = ((uint)RequesterId.Bdf << 16)
                      | ((uint)Tag << 8)
                      | (uint)(LowerAddress & 0x7F);
        }
        else if (IsConfig)
        {
            dwords[1] = ((uint)RequesterId.Bdf << 16)
                      | ((uint)Tag << 8)
                      | ((uint)(LastBe & 0x0F) << 4)
                      | (uint)(FirstBe & 0x0F);
            dwords[2] = ((uint)CompleterId.Bdf << 16)
                      | (uint)((RegisterNumber & 0x3FF) << 2);
        }
        else if (IsMessage)
        {
            dwords[1] = ((uint)RequesterId.Bdf << 16)
                      | ((uint)Tag << 8)
                      | MessageCode;
            dwords[2] = (uint)(MessageHeaderData >> 32);
            dwords[3] = (uint)(MessageHeaderData & 0xFFFFFFFFUL);
        }
        else
        {
            dwords[1] = ((uint)RequesterId.Bdf << 16)
                      | ((uint)Tag << 8)
                      | ((uint)(LastBe & 0x0F) << 4)
                      | (uint)(FirstBe & 0x0F);
            ulong alignedAddr = Address & ~3UL;
            if (Is4DwHeader)
            {
                dwords[2] = (uint)(alignedAddr >> 32);
                dwords[3] = (uint)(alignedAddr & 0xFFFFFFFCUL) | (uint)(At & 0x03);
            }
            else
            {
                dwords[2] = (uint)(alignedAddr & 0xFFFFFFFCUL);
            }
        }

        if (HasData && Data.Length > 0)
            Data.CopyTo(dwords, hdrCount);

        if (emitEcrc)
            dwords[^1] = ComputeEcrc32(dwords.AsSpan(0, dwords.Length - 1));

        return dwords;
    }

    /// <summary>Unpacks wire big-endian 32-bit DWs into a <see cref="Tlp"/>, validating ECRC when <c>TD=1</c>.</summary>
    public static Tlp UnpackDwords(ReadOnlySpan<uint> dwords)
    {
        if (dwords.Length < 3) throw new ArgumentException("TLP requires at least 3 DWs.");
        uint dw0 = dwords[0];
        var fmtType = (TlpType)(byte)(dw0 >> 24);
        bool hasData = ((byte)fmtType & 0x40) != 0;
        bool is4Dw = ((byte)fmtType & 0x20) != 0;
        int hdrLen = is4Dw ? 4 : 3;
        if (dwords.Length < hdrLen) throw new ArgumentException("Truncated 4DW TLP header.");

        int rawLen = (int)(dw0 & 0x3FFU);
        int lenDw = rawLen == 0 ? 1024 : rawLen;
        bool td = ((dw0 >> 15) & 1U) != 0;
        int expectedLen = hdrLen + (hasData ? lenDw : 0) + (td ? 1 : 0);
        if (dwords.Length < expectedLen)
            throw new InvalidDataException($"TLP length mismatch: expected at least {expectedLen} DWs, got {dwords.Length}.");

        if (td)
        {
            uint expectedEcrc = ComputeEcrc32(dwords[..(expectedLen - 1)]);
            uint actualEcrc = dwords[expectedLen - 1];
            if (expectedEcrc != actualEcrc)
                throw new InvalidDataException($"PCIe ECRC mismatch: expected 0x{expectedEcrc:X8}, got 0x{actualEcrc:X8}.");
        }

        byte attrVal = (byte)(((dw0 >> 12) & 0x03U) | (((dw0 >> 18) & 0x01U) << 2));
        var tlp = new Tlp
        {
            FmtType = fmtType,
            Tc = (byte)((dw0 >> 20) & 0x07U),
            Td = td,
            Ep = ((dw0 >> 14) & 1U) != 0,
            Attr = (TlpAttributes)attrVal,
            At = (byte)((dw0 >> 10) & 0x03U),
            LengthDwords = lenDw
        };

        if (tlp.IsCompletion)
        {
            tlp.CompleterId = PcieId.FromBdf((ushort)(dwords[1] >> 16));
            tlp.Status = (TlpCompletionStatus)(byte)((dwords[1] >> 13) & 0x07U);
            int bc = (int)(dwords[1] & 0xFFFU);
            tlp.ByteCount = bc == 0 ? 4096 : bc;
            tlp.RequesterId = PcieId.FromBdf((ushort)(dwords[2] >> 16));
            tlp.Tag = (byte)((dwords[2] >> 8) & 0xFFU);
            tlp.LowerAddress = (byte)(dwords[2] & 0x7FU);
        }
        else if (tlp.IsConfig)
        {
            tlp.RequesterId = PcieId.FromBdf((ushort)(dwords[1] >> 16));
            tlp.Tag = (byte)((dwords[1] >> 8) & 0xFFU);
            tlp.LastBe = (byte)((dwords[1] >> 4) & 0x0FU);
            tlp.FirstBe = (byte)(dwords[1] & 0x0FU);
            tlp.CompleterId = PcieId.FromBdf((ushort)(dwords[2] >> 16));
            tlp.RegisterNumber = (int)((dwords[2] >> 2) & 0x3FFU);
        }
        else if (tlp.IsMessage)
        {
            tlp.RequesterId = PcieId.FromBdf((ushort)(dwords[1] >> 16));
            tlp.Tag = (byte)((dwords[1] >> 8) & 0xFFU);
            tlp.MessageCode = (byte)(dwords[1] & 0xFFU);
            tlp.MessageHeaderData = ((ulong)dwords[2] << 32) | dwords[3];
        }
        else
        {
            tlp.RequesterId = PcieId.FromBdf((ushort)(dwords[1] >> 16));
            tlp.Tag = (byte)((dwords[1] >> 8) & 0xFFU);
            tlp.LastBe = (byte)((dwords[1] >> 4) & 0x0FU);
            tlp.FirstBe = (byte)(dwords[1] & 0x0FU);
            tlp.Address = is4Dw
                ? (((ulong)dwords[2] << 32) | (dwords[3] & 0xFFFFFFFCUL))
                : (dwords[2] & 0xFFFFFFFCUL);
        }

        if (hasData)
            tlp.Data = dwords.Slice(hdrLen, lenDw).ToArray();

        return tlp;
    }

    /// <summary>Splits a Memory/IO read response into RCB-aligned <see cref="TlpType.CplD"/> packets honoring <paramref name="maxPayloadSize"/>.</summary>
    public static List<Tlp> SplitCompletions(
        Tlp request,
        ReadOnlySpan<uint> dwords,
        PcieId completerId,
        int maxPayloadSize = 128,
        int readCompletionBoundary = 64)
    {
        ArgumentNullException.ThrowIfNull(request);
        int totalByteCount = request.ComputeByteCount();
        int maxDw = Math.Max(1, maxPayloadSize / 4);
        int rcbDw = Math.Max(1, readCompletionBoundary / 4);

        var result = new List<Tlp>();
        int dwPos = 0;
        int remBytes = totalByteCount;
        ulong curByteAddr = (request.Address & ~3UL) + (ulong)request.FirstByteOffset();

        while (dwPos < dwords.Length)
        {
            int curDwOffsetInRcb = (int)((curByteAddr / 4UL) % (ulong)rcbDw);
            int dwsToFirstRcb = rcbDw - curDwOffsetInRcb;
            int maxAllowed = Math.Min(maxDw, dwords.Length - dwPos);
            int takeDw = Math.Min(maxAllowed, dwsToFirstRcb == 0 ? maxDw : Math.Max(1, ((maxAllowed - dwsToFirstRcb) / rcbDw) * rcbDw + dwsToFirstRcb));
            if (takeDw > dwords.Length - dwPos) takeDw = dwords.Length - dwPos;
            if (takeDw < 1) takeDw = 1;

            var cpl = new Tlp
            {
                FmtType = TlpType.CplD,
                Tc = request.Tc,
                Attr = request.Attr,
                LengthDwords = takeDw,
                CompleterId = completerId,
                RequesterId = request.RequesterId,
                Tag = request.Tag,
                Status = TlpCompletionStatus.SuccessfulCompletion,
                ByteCount = remBytes,
                LowerAddress = (byte)(curByteAddr & 0x7FUL),
                Data = dwords.Slice(dwPos, takeDw).ToArray()
            };
            result.Add(cpl);

            int bytesConsumed = dwPos == 0
                ? (takeDw * 4 - request.FirstByteOffset())
                : (takeDw * 4);
            remBytes = Math.Max(0, remBytes - bytesConsumed);
            dwPos += takeDw;
            curByteAddr = (curByteAddr & ~3UL) + (ulong)(takeDw * 4);
        }
        return result;
    }

    /// <summary>Computes PCIe ECRC-32 over header + payload DWs (with Type-0/EP variant bits set per PCIe Base Spec).</summary>
    public static uint ComputeEcrc32(ReadOnlySpan<uint> headerAndPayloadDwords)
    {
        uint crc = 0xFFFFFFFFU;
        for (int i = 0; i < headerAndPayloadDwords.Length; i++)
        {
            uint dw = headerAndPayloadDwords[i];
            if (i == 0) dw |= (1U << 23) | (1U << 14); // PCIe ECRC masks invariant/variant Type0 bit + EP bit
            for (int b = 0; b < 4; b++)
            {
                byte octet = (byte)(dw >> (b * 8));
                crc = (crc >> 8) ^ Crc32Table[(crc ^ octet) & 0xFFU];
            }
        }
        return ~crc;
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
