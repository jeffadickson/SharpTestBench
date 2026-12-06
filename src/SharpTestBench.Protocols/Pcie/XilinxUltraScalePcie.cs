using System.Buffers.Binary;
using System.Numerics;

namespace SharpTestBench.Protocols.Pcie.Xilinx;

/// <summary>Xilinx UltraScale / UltraScale+ PCIe Hard IP AXI-Stream bus bundle (<c>RQ</c>, <c>RC</c>, <c>CQ</c>, <c>CC</c>).</summary>
public sealed class XilinxPcieAxisBus
{
    /// <summary>User clock shared across <c>RQ</c>/<c>RC</c>/<c>CQ</c>/<c>CC</c> AXIS interfaces.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Requester Request AXIS bus (DUT -&gt; BFM).</summary>
    public required AxiStreamBus Rq { get; init; }
    /// <summary>Requester Completion AXIS bus (BFM -&gt; DUT).</summary>
    public required AxiStreamBus Rc { get; init; }
    /// <summary>Completer Request AXIS bus (BFM -&gt; DUT).</summary>
    public required AxiStreamBus Cq { get; init; }
    /// <summary>Completer Completion AXIS bus (DUT -&gt; BFM).</summary>
    public required AxiStreamBus Cc { get; init; }
    /// <summary>Optional <c>user_lnk_up</c> pin driven high when link is active.</summary>
    public IBitPin? UserLnkUp { get; init; }
    /// <summary>Optional <c>cfg_interrupt_msi_enable</c> / <c>cfg_interrupt_msix_enable</c> vector.</summary>
    public IWideVectorPin? CfgInterruptMsiEnable { get; init; }
    /// <summary>Optional <c>cfg_interrupt_msi_int</c> pulse input.</summary>
    public IWideVectorPin? CfgInterruptMsiInt { get; init; }
    /// <summary>Optional <c>cfg_interrupt_msi_sent</c> pulse output.</summary>
    public IBitPin? CfgInterruptMsiSent { get; init; }

    /// <summary>Auto-wires a <see cref="XilinxPcieAxisBus"/> from standard <c>m_axis_rq</c>, <c>s_axis_rc</c>, <c>m_axis_cq</c>, <c>s_axis_cc</c> prefixes.</summary>
    public static XilinxPcieAxisBus FromPrefix(
        IPinResolver resolver,
        IProtocolClock clock,
        string rqPrefix = "m_axis_rq",
        string rcPrefix = "s_axis_rc",
        string cqPrefix = "m_axis_cq",
        string ccPrefix = "s_axis_cc")
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(clock);
        return new XilinxPcieAxisBus
        {
            Clock = clock,
            Rq = AxiStreamBus.FromPrefix(resolver, clock, rqPrefix),
            Rc = AxiStreamBus.FromPrefix(resolver, clock, rcPrefix),
            Cq = AxiStreamBus.FromPrefix(resolver, clock, cqPrefix),
            Cc = AxiStreamBus.FromPrefix(resolver, clock, ccPrefix),
            UserLnkUp = resolver.OptionalBit("", "user_lnk_up"),
            CfgInterruptMsiEnable = resolver.OptionalWide("", "cfg_interrupt_msi_enable"),
            CfgInterruptMsiInt = resolver.OptionalWide("", "cfg_interrupt_msi_int"),
            CfgInterruptMsiSent = resolver.OptionalBit("", "cfg_interrupt_msi_sent")
        };
    }
}

/// <summary>Xilinx UltraScale PCIe Hard IP Endpoint device model (PG156, up to Gen3 x16) bridging <see cref="PcieDevice"/> to AXIS <c>RQ/RC/CQ/CC</c>.</summary>
public class UltraScalePcieDevice : PcieDevice
{
    readonly XilinxPcieAxisBus bus;
    readonly AxiStreamSink rqSink;
    readonly AxiStreamSource rcSource;
    readonly AxiStreamSource cqSource;
    readonly AxiStreamSink ccSink;
    readonly Dictionary<ulong, Tlp> pendingCqReqs = [];
    byte ccTagSeq;

    /// <summary>Creates a Xilinx UltraScale PCIe Hard IP BFM bound to <paramref name="bus"/>.</summary>
    public UltraScalePcieDevice(XilinxPcieAxisBus bus, ushort vendorId = 0x10EE, ushort deviceId = 0x8038)
        : base(vendorId, deviceId, createDefaultFunction: true)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        rqSink = new AxiStreamSink(bus.Rq);
        rcSource = new AxiStreamSource(bus.Rc);
        cqSource = new AxiStreamSource(bus.Cq);
        ccSink = new AxiStreamSink(bus.Cc);
        bus.UserLnkUp?.Write(true);
    }

    /// <summary>Pushes downstream Memory/IO TLPs from the PCIe fabric onto the DUT's <c>CQ</c> AXIS interface and completions onto <c>RC</c>.</summary>
    protected override async Task HandleDownstreamTlpAsync(Tlp tlp)
    {
        if (tlp.IsConfig)
        {
            await base.HandleDownstreamTlpAsync(tlp);
            return;
        }
        if (tlp.IsCompletion)
        {
            byte[] rcFrame = EncodeRcDescriptor(tlp);
            await rcSource.SendAsync(new AxiStreamFrame(rcFrame));
            return;
        }
        if (tlp.IsMemory || tlp.IsIo)
        {
            // Also check local config BAR hit & forward as CQ descriptor to the FPGA user logic.
            byte[] cqBytes = EncodeCqDescriptor(tlp, out uint sidebandFirstBeLastBe);
            if (!tlp.HasData)
                pendingCqReqs[tlp.Tag] = tlp;
            await cqSource.SendAsync(new AxiStreamFrame(cqBytes, user: new BigInteger(sidebandFirstBeLastBe)));
        }
    }

    /// <summary>Runs the <c>RQ</c> (DUT DMA request) and <c>CC</c> (DUT completion) receivers until <paramref name="ct"/> is cancelled.</summary>
    public Task ServeAsync(CancellationToken ct) => Task.WhenAll(ServeRqAsync(ct), ServeCcAsync(ct));

    async Task ServeRqAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var frame = await rqSink.RecvAsync(compact: true, ct);
            var tlp = DecodeRqDescriptor(frame, functionsId: Functions[0].Id);
            await UpstreamPort.SendTlpAsync(tlp);
        }
    }

    async Task ServeCcAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var frame = await ccSink.RecvAsync(compact: true, ct);
            var tlp = DecodeCcDescriptor(frame, Functions[0].Id);
            await UpstreamPort.SendTlpAsync(tlp);
        }
    }

    /// <summary>Encodes a 16-byte Xilinx CQ 4DW descriptor + payload for <c>m_axis_cq</c>.</summary>
    public static byte[] EncodeCqDescriptor(Tlp tlp, out uint userBe)
    {
        byte[] payload = tlp.HasData ? tlp.GetPayloadBytes() : [];
        int payloadDw = tlp.HasData ? tlp.LengthDwords : 0;
        byte[] frame = new byte[16 + payloadDw * 4];
        ulong alignedAddr = tlp.Address & ~3UL;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(0, 4), (uint)(alignedAddr & 0xFFFFFFFCUL));
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4, 4), (uint)(alignedAddr >> 32));
        byte reqType = tlp.FmtType switch
        {
            TlpType.MRd32 or TlpType.MRd64 => 0x0,
            TlpType.MWr32 or TlpType.MWr64 => 0x1,
            TlpType.IoRd => 0x2,
            TlpType.IoWr => 0x3,
            _ => 0x0
        };
        uint dw2 = ((uint)(tlp.LengthDwords & 0x7FF)) | ((uint)reqType << 11) | ((uint)tlp.RequesterId.Bdf << 16);
        uint dw3 = tlp.Tag | ((uint)tlp.Tc << 25) | ((uint)(byte)tlp.Attr << 28);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(8, 4), dw2);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(12, 4), dw3);
        payload.CopyTo(frame, 16);
        userBe = (uint)(tlp.FirstBe & 0xF) | ((uint)(tlp.LastBe & 0xF) << 4);
        return frame;
    }

    /// <summary>Decodes a 16-byte Xilinx RQ 4DW descriptor + payload from <c>m_axis_rq</c>.</summary>
    public static Tlp DecodeRqDescriptor(AxiStreamFrame frame, PcieId functionsId)
    {
        ReadOnlySpan<byte> buf = frame.Data;
        if (buf.Length < 16) throw new InvalidDataException($"Xilinx RQ descriptor requires at least 16 bytes (got {buf.Length}).");
        ulong addr = ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(4, 4)) << 32)
                   | (BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(0, 4)) & 0xFFFFFFFCUL);
        uint dw2 = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(8, 4));
        uint dw3 = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(12, 4));
        int dwLen = (int)(dw2 & 0x7FFU);
        byte reqType = (byte)((dw2 >> 11) & 0xFU);
        byte tag = (byte)(dw3 & 0xFFU);
        uint userBe = frame.User is { Length: > 0 } ? (uint)(frame.User[0] & 0xFF) : 0xFFU;
        byte firstBe = (byte)(userBe & 0xF);
        byte lastBe = (byte)((userBe >> 4) & 0xF);

        var tlpType = reqType switch
        {
            0x0 => addr > uint.MaxValue ? TlpType.MRd64 : TlpType.MRd32,
            0x1 => addr > uint.MaxValue ? TlpType.MWr64 : TlpType.MWr32,
            0x2 => TlpType.IoRd,
            0x3 => TlpType.IoWr,
            _ => TlpType.MRd32
        };

        var tlp = new Tlp
        {
            FmtType = tlpType,
            Address = addr,
            LengthDwords = dwLen,
            RequesterId = functionsId,
            Tag = tag,
            FirstBe = firstBe == 0 ? (byte)0xF : firstBe,
            LastBe = dwLen > 1 && lastBe == 0 ? (byte)0xF : lastBe
        };
        if (tlp.HasData && buf.Length > 16)
        {
            int count = Math.Min(dwLen, (buf.Length - 16) / 4);
            var dwords = new uint[count];
            for (int i = 0; i < count; i++)
                dwords[i] = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(16 + i * 4, 4));
            tlp.Data = dwords;
        }
        return tlp;
    }

    /// <summary>Encodes a 12-byte Xilinx RC 3DW descriptor + payload for <c>s_axis_rc</c>.</summary>
    public static byte[] EncodeRcDescriptor(Tlp cpl)
    {
        int dwCount = cpl.HasData ? cpl.Data.Length : 0;
        byte[] frame = new byte[12 + dwCount * 4];
        uint dw0 = (uint)(cpl.LowerAddress & 0x7F) | (1U << 11) | ((uint)(cpl.ByteCount & 0x1FFF) << 16);
        uint dw1 = (uint)(dwCount & 0x7FF) | ((uint)(byte)cpl.Status << 11) | ((uint)cpl.RequesterId.Bdf << 16);
        uint dw2 = (uint)cpl.Tag | ((uint)cpl.CompleterId.Bdf << 8) | ((uint)cpl.Tc << 25);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(0, 4), dw0);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4, 4), dw1);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(8, 4), dw2);
        for (int i = 0; i < dwCount; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(12 + i * 4, 4), cpl.Data[i]);
        return frame;
    }

    /// <summary>Decodes a 12-byte Xilinx CC 3DW descriptor + payload from <c>s_axis_cc</c>.</summary>
    public Tlp DecodeCcDescriptor(AxiStreamFrame frame, PcieId completerId)
    {
        ReadOnlySpan<byte> buf = frame.Data;
        if (buf.Length < 12) throw new InvalidDataException($"Xilinx CC descriptor requires at least 12 bytes (got {buf.Length}).");
        uint dw0 = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(0, 4));
        uint dw1 = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(4, 4));
        uint dw2 = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(8, 4));
        byte lowerAddr = (byte)(dw0 & 0x7FU);
        int byteCount = (int)((dw0 >> 16) & 0x1FFFU);
        int dwLen = (int)(dw1 & 0x7FFU);
        var status = (TlpCompletionStatus)(byte)((dw1 >> 11) & 0x7U);
        PcieId reqId = PcieId.FromBdf((ushort)(dw1 >> 16));
        byte tag = (byte)(dw2 & 0xFFU);
        if (reqId.Bdf == 0 && pendingCqReqs.TryGetValue(tag, out var orig))
            reqId = orig.RequesterId;
        _ = ccTagSeq++;

        var tlp = new Tlp
        {
            FmtType = dwLen > 0 ? TlpType.CplD : TlpType.Cpl,
            CompleterId = completerId,
            RequesterId = reqId,
            Tag = tag,
            Status = status,
            ByteCount = byteCount,
            LowerAddress = lowerAddr,
            LengthDwords = dwLen
        };
        if (dwLen > 0 && buf.Length >= 12 + dwLen * 4)
        {
            tlp.Data = new uint[dwLen];
            for (int i = 0; i < dwLen; i++)
                tlp.Data[i] = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(12 + i * 4, 4));
        }
        return tlp;
    }
}

/// <summary>Xilinx UltraScale+ PCIe Hard IP Endpoint device model (PG213, Gen3 x16 / Gen4 x8).</summary>
public sealed class UltraScalePlusPcieDevice : UltraScalePcieDevice
{
    /// <summary>Creates a Xilinx UltraScale+ PCIe Hard IP BFM bound to <paramref name="bus"/>.</summary>
    public UltraScalePlusPcieDevice(XilinxPcieAxisBus bus, ushort vendorId = 0x10EE, ushort deviceId = 0x9038)
        : base(bus, vendorId, deviceId)
    {
        var cap = Functions[0].Config.GetCapability<PcieExpressCapability>();
        if (cap is not null)
        {
            cap.CurrentLinkSpeed = PcieSpeed.Gen4;
            cap.CurrentLinkWidth = PcieWidth.X8;
        }
    }
}
