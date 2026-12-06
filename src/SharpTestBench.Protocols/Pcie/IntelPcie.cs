using System.Buffers.Binary;

namespace SharpTestBench.Protocols.Pcie.Intel;

/// <summary>Intel Stratix 10 (H-Tile / L-Tile) and Agilex (P-Tile) Avalon-ST PCIe Hard IP signal bundle.</summary>
public sealed class IntelAvstPcieBus
{
    /// <summary>Shared PLD clock (<c>pld_clk</c> / <c>coreclkout_hip</c>).</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Receive Avalon-ST payload (<c>rx_st_data</c>).</summary>
    public required IWideVectorPin RxStData { get; init; }
    /// <summary>Receive Avalon-ST valid (<c>rx_st_valid</c>).</summary>
    public required IBitPin RxStValid { get; init; }
    /// <summary>Receive Avalon-ST ready (<c>rx_st_ready</c>).</summary>
    public required IBitPin RxStReady { get; init; }
    /// <summary>Receive Avalon-ST start of packet (<c>rx_st_sop</c>).</summary>
    public required IBitPin RxStSop { get; init; }
    /// <summary>Receive Avalon-ST end of packet (<c>rx_st_eop</c>).</summary>
    public required IBitPin RxStEop { get; init; }
    /// <summary>Optional receive empty symbol count (<c>rx_st_empty</c>).</summary>
    public IWideVectorPin? RxStEmpty { get; init; }
    /// <summary>Optional P-Tile receive sideband TLP header (<c>rx_st_hdr</c>, 128-bit).</summary>
    public IWideVectorPin? RxStHdr { get; init; }
    /// <summary>Optional receive BAR hit indicator (<c>rx_st_bar_range</c>).</summary>
    public IWideVectorPin? RxStBarRange { get; init; }

    /// <summary>Transmit Avalon-ST payload (<c>tx_st_data</c>).</summary>
    public required IWideVectorPin TxStData { get; init; }
    /// <summary>Transmit Avalon-ST valid (<c>tx_st_valid</c>).</summary>
    public required IBitPin TxStValid { get; init; }
    /// <summary>Transmit Avalon-ST ready (<c>tx_st_ready</c>).</summary>
    public required IBitPin TxStReady { get; init; }
    /// <summary>Transmit Avalon-ST start of packet (<c>tx_st_sop</c>).</summary>
    public required IBitPin TxStSop { get; init; }
    /// <summary>Transmit Avalon-ST end of packet (<c>tx_st_eop</c>).</summary>
    public required IBitPin TxStEop { get; init; }
    /// <summary>Optional transmit empty symbol count (<c>tx_st_empty</c>).</summary>
    public IWideVectorPin? TxStEmpty { get; init; }
    /// <summary>Optional P-Tile transmit sideband TLP header (<c>tx_st_hdr</c>, 128-bit).</summary>
    public IWideVectorPin? TxStHdr { get; init; }

    /// <summary>Auto-wires an <see cref="IntelAvstPcieBus"/> using <paramref name="resolver"/> and <paramref name="prefix"/>.</summary>
    public static IntelAvstPcieBus FromPrefix(IPinResolver resolver, IProtocolClock clock, string prefix = "")
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(clock);
        return new IntelAvstPcieBus
        {
            Clock = clock,
            RxStData = resolver.RequireWide(prefix, "rx_st_data"),
            RxStValid = resolver.RequireBit(prefix, "rx_st_valid"),
            RxStReady = resolver.RequireBit(prefix, "rx_st_ready"),
            RxStSop = resolver.RequireBit(prefix, "rx_st_sop"),
            RxStEop = resolver.RequireBit(prefix, "rx_st_eop"),
            RxStEmpty = resolver.OptionalWide(prefix, "rx_st_empty"),
            RxStHdr = resolver.OptionalWide(prefix, "rx_st_hdr"),
            RxStBarRange = resolver.OptionalWide(prefix, "rx_st_bar_range"),
            TxStData = resolver.RequireWide(prefix, "tx_st_data"),
            TxStValid = resolver.RequireBit(prefix, "tx_st_valid"),
            TxStReady = resolver.RequireBit(prefix, "tx_st_ready"),
            TxStSop = resolver.RequireBit(prefix, "tx_st_sop"),
            TxStEop = resolver.RequireBit(prefix, "tx_st_eop"),
            TxStEmpty = resolver.OptionalWide(prefix, "tx_st_empty"),
            TxStHdr = resolver.OptionalWide(prefix, "tx_st_hdr")
        };
    }
}

/// <summary>Intel Stratix 10 H-Tile / L-Tile PCIe Hard IP Endpoint device model (Gen3 x16) bridging <see cref="PcieDevice"/> to Avalon-ST.</summary>
public class Stratix10PcieDevice : PcieDevice
{
    readonly IntelAvstPcieBus bus;
    readonly Queue<Tlp> rxQueue = new();
    readonly int beatBytes;

    /// <summary>Creates an Intel Stratix 10 H-Tile/L-Tile PCIe BFM bound to <paramref name="bus"/>.</summary>
    public Stratix10PcieDevice(IntelAvstPcieBus bus, ushort vendorId = 0x1172, ushort deviceId = 0xE001)
        : base(vendorId, deviceId, createDefaultFunction: true)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        beatBytes = Math.Max(8, bus.RxStData.Width / 8);
        this.bus.RxStValid.Write(false);
        this.bus.RxStSop.Write(false);
        this.bus.RxStEop.Write(false);
        this.bus.TxStReady.Write(false);
    }

    /// <summary>Whether this IP core passes headers in <c>rx_st_hdr</c>/<c>tx_st_hdr</c> sideband instead of inline data.</summary>
    protected virtual bool HeaderInSideband => false;

    /// <summary>Forwards inbound Memory/IO/Completion TLPs to the FPGA DUT over <c>rx_st_*</c>.</summary>
    protected override async Task HandleDownstreamTlpAsync(Tlp tlp)
    {
        if (tlp.IsConfig)
        {
            await base.HandleDownstreamTlpAsync(tlp);
            return;
        }
        rxQueue.Enqueue(tlp);
        await Task.CompletedTask;
    }

    /// <summary>Serves <c>rx_st</c> (fabric -&gt; DUT) and <c>tx_st</c> (DUT -&gt; fabric) Avalon-ST streams until <paramref name="ct"/> is cancelled.</summary>
    public Task ServeAsync(CancellationToken ct) => Task.WhenAll(DriveRxAsync(ct), ReceiveTxAsync(ct));

    async Task DriveRxAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (rxQueue.Count == 0)
            {
                bus.RxStValid.Write(false);
                bus.RxStSop.Write(false);
                bus.RxStEop.Write(false);
                await bus.Clock.RisingEdgeAsync(ct);
                continue;
            }

            var tlp = rxQueue.Dequeue();
            uint[] dwords = tlp.PackDwords();
            int hdrDws = tlp.Is4DwHeader ? 4 : 3;
            byte[] hdrBytes = new byte[16];
            for (int i = 0; i < hdrDws; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(hdrBytes.AsSpan(i * 4, 4), dwords[i]);

            uint[] streamDws = HeaderInSideband ? dwords[hdrDws..] : dwords;
            int totalBytes = Math.Max(4, streamDws.Length * 4);
            byte[] payloadBytes = new byte[totalBytes];
            for (int i = 0; i < streamDws.Length; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(payloadBytes.AsSpan(i * 4, 4), streamDws[i]);

            int beats = Math.Max(1, (payloadBytes.Length + beatBytes - 1) / beatBytes);
            for (int b = 0; b < beats; b++)
            {
                byte[] beatBuf = new byte[beatBytes];
                int copy = Math.Min(beatBytes, payloadBytes.Length - b * beatBytes);
                if (copy > 0) payloadBytes.AsSpan(b * beatBytes, copy).CopyTo(beatBuf);
                bus.RxStData.WriteBytes(beatBuf);
                bus.RxStSop.Write(b == 0);
                bus.RxStEop.Write(b == beats - 1);
                int empty = b == beats - 1 ? (beatBytes - copy) / 4 : 0;
                bus.RxStEmpty?.WriteUInt64((ulong)Math.Max(0, empty));
                if (b == 0 && HeaderInSideband) bus.RxStHdr?.WriteBytes(hdrBytes);
                bus.RxStValid.Write(true);
                while (true)
                {
                    await bus.Clock.RisingEdgeAsync(ct);
                    if (bus.RxStReady.Read()) break;
                }
            }
            bus.RxStValid.Write(false);
            bus.RxStSop.Write(false);
            bus.RxStEop.Write(false);
        }
    }

    async Task ReceiveTxAsync(CancellationToken ct)
    {
        var assembled = new List<byte>();
        byte[]? sidebandHdr = null;
        byte[] scratch = new byte[beatBytes];
        bus.TxStReady.Write(true);

        while (!ct.IsCancellationRequested)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (!bus.TxStValid.Read()) continue;

            bus.TxStData.ReadBytes(scratch);
            bool sop = bus.TxStSop.Read();
            bool eop = bus.TxStEop.Read();
            if (sop)
            {
                assembled.Clear();
                if (HeaderInSideband && bus.TxStHdr is not null)
                {
                    sidebandHdr = new byte[16];
                    bus.TxStHdr.ReadBytes(sidebandHdr);
                }
                else
                {
                    sidebandHdr = null;
                }
            }

            int emptyBytes = eop && bus.TxStEmpty is not null ? (int)bus.TxStEmpty.ReadUInt64() * 4 : 0;
            int validBytes = Math.Max(0, beatBytes - emptyBytes);
            assembled.AddRange(scratch.AsSpan(0, validBytes));

            if (eop)
            {
                var dws = new List<uint>();
                if (HeaderInSideband && sidebandHdr is not null)
                {
                    uint dw0 = BinaryPrimitives.ReadUInt32LittleEndian(sidebandHdr.AsSpan(0, 4));
                    bool is4Dw = (((byte)(dw0 >> 24)) & 0x20) != 0;
                    int hdrLen = is4Dw ? 4 : 3;
                    for (int i = 0; i < hdrLen; i++)
                        dws.Add(BinaryPrimitives.ReadUInt32LittleEndian(sidebandHdr.AsSpan(i * 4, 4)));
                    for (int i = 0; i + 4 <= assembled.Count; i += 4)
                        dws.Add(BinaryPrimitives.ReadUInt32LittleEndian(assembled.ToArray().AsSpan(i, 4)));
                }
                else
                {
                    byte[] arr = [.. assembled];
                    for (int i = 0; i + 4 <= arr.Length; i += 4)
                        dws.Add(BinaryPrimitives.ReadUInt32LittleEndian(arr.AsSpan(i, 4)));
                }

                var tlp = Tlp.UnpackDwords([.. dws]);
                tlp.RequesterId = Functions[0].Id;
                await UpstreamPort.SendTlpAsync(tlp);
            }
        }
    }
}

/// <summary>Intel Stratix 10 DX / Agilex P-Tile PCIe Hard IP Endpoint device model (Gen4 x16, sideband header Avalon-ST).</summary>
public sealed class PTilePcieDevice : Stratix10PcieDevice
{
    /// <summary>Creates an Intel P-Tile PCIe BFM bound to <paramref name="bus"/>.</summary>
    public PTilePcieDevice(IntelAvstPcieBus bus, ushort vendorId = 0x8086, ushort deviceId = 0x09C4)
        : base(bus, vendorId, deviceId)
    {
        var cap = Functions[0].Config.GetCapability<PcieExpressCapability>();
        if (cap is not null)
        {
            cap.CurrentLinkSpeed = PcieSpeed.Gen4;
            cap.CurrentLinkWidth = PcieWidth.X16;
        }
    }

    /// <inheritdoc />
    protected override bool HeaderInSideband => true;
}
