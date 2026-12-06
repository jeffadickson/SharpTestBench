namespace SharpTestBench.Protocols.Ethernet;

/// <summary>Ethernet frame transferred over MII, GMII, or RGMII (matching <c>cocotbext.eth.GmiiFrame</c>).</summary>
public sealed class GmiiFrame
{
    /// <summary>Raw wire bytes including preamble, SFD, MAC payload, and FCS.</summary>
    public byte[] Data { get; set; }

    /// <summary>Optional per-byte error indicator (<c>tx_er</c> / <c>rx_er</c>).</summary>
    public bool[] Error { get; set; }

    /// <summary>Simulation timestamp (ps) at start of preamble.</summary>
    public ulong SimTimeStart { get; set; }

    /// <summary>Simulation timestamp (ps) when SFD (<c>0xD5</c>) was transferred.</summary>
    public ulong SimTimeSfd { get; set; }

    /// <summary>Simulation timestamp (ps) of the last frame byte.</summary>
    public ulong SimTimeEnd { get; set; }

    /// <summary>Optional completion source resolved with this frame once transmission finishes.</summary>
    public TaskCompletionSource<GmiiFrame>? TxComplete { get; set; }

    /// <summary>Creates a <see cref="GmiiFrame"/> from raw wire bytes and optional per-byte error flags.</summary>
    public GmiiFrame(byte[] data, bool[]? error = null, TaskCompletionSource<GmiiFrame>? txComplete = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        Data = (byte[])data.Clone();
        Error = error is null ? new bool[Data.Length] : (bool[])error.Clone();
        TxComplete = txComplete;
    }

    /// <summary>Builds a wire <see cref="GmiiFrame"/> from an Ethernet frame payload (MAC header + payload), optionally padding to 60 bytes, appending CRC-32 FCS, and prepending 7x<c>0x55</c> + <c>0xD5</c>.</summary>
    public static GmiiFrame FromPayload(
        ReadOnlySpan<byte> payload,
        bool padAndFcs = true,
        bool includePreambleAndSfd = true,
        TaskCompletionSource<GmiiFrame>? txComplete = null)
    {
        byte[] body;
        if (padAndFcs)
        {
            int paddedLen = Math.Max(60, payload.Length);
            body = new byte[paddedLen + 4];
            payload.CopyTo(body);
            uint fcs = EthernetFrame.ComputeCrc32(body.AsSpan(0, paddedLen));
            body[paddedLen] = (byte)(fcs & 0xFF);
            body[paddedLen + 1] = (byte)((fcs >> 8) & 0xFF);
            body[paddedLen + 2] = (byte)((fcs >> 16) & 0xFF);
            body[paddedLen + 3] = (byte)((fcs >> 24) & 0xFF);
        }
        else
        {
            body = payload.ToArray();
        }

        if (!includePreambleAndSfd)
            return new GmiiFrame(body, txComplete: txComplete);

        byte[] wire = new byte[8 + body.Length];
        for (int i = 0; i < 7; i++) wire[i] = 0x55;
        wire[7] = 0xD5;
        body.CopyTo(wire, 8);
        return new GmiiFrame(wire, txComplete: txComplete);
    }

    /// <summary>Returns true if the frame has no errors, contains a valid SFD, and passes IEEE 802.3 CRC-32 FCS verification.</summary>
    public bool CheckFcs()
    {
        for (int i = 0; i < Error.Length; i++)
            if (Error[i]) return false;
        int start = FindFrameBodyStart();
        if (Data.Length - start < 64) return false;
        var withoutFcs = Data.AsSpan(start, Data.Length - start - 4);
        uint expected = EthernetFrame.ComputeCrc32(withoutFcs);
        int fcsOff = Data.Length - 4;
        uint actual = (uint)(Data[fcsOff] | (Data[fcsOff + 1] << 8) | (Data[fcsOff + 2] << 16) | (Data[fcsOff + 3] << 24));
        return expected == actual;
    }

    /// <summary>Extracts the MAC frame bytes after preamble+SFD, optionally validating and stripping the trailing 4-byte CRC-32 FCS.</summary>
    public byte[] GetPayload(bool stripFcs = true, bool validateFcs = true)
    {
        int start = FindFrameBodyStart();
        if (stripFcs)
        {
            if (Data.Length - start < 4) throw new InvalidDataException("GMII frame too short to contain FCS.");
            if (validateFcs && !CheckFcs()) throw new InvalidDataException("GMII frame failed CRC-32 FCS or error check.");
            return Data.AsSpan(start, Data.Length - start - 4).ToArray();
        }
        return Data.AsSpan(start).ToArray();
    }

    int FindFrameBodyStart()
    {
        for (int i = 0; i < Data.Length && i < 16; i++)
        {
            if (Data[i] == 0xD5) return i + 1;
            if (Data[i] != 0x55) return 0;
        }
        return 0;
    }
}

/// <summary>Ethernet frame transferred over 32-bit or 64-bit XGMII (matching <c>cocotbext.eth.XgmiiFrame</c>).</summary>
public sealed class XgmiiFrame
{
    /// <summary>XGMII Idle control character (<c>0x07</c>).</summary>
    public const byte CtrlIdle = 0x07;
    /// <summary>XGMII Start control character (<c>0xFB</c>).</summary>
    public const byte CtrlStart = 0xFB;
    /// <summary>XGMII Terminate control character (<c>0xFD</c>).</summary>
    public const byte CtrlTerminate = 0xFD;
    /// <summary>XGMII Error control character (<c>0xFE</c>).</summary>
    public const byte CtrlError = 0xFE;
    /// <summary>XGMII Sequence ordered-set character (<c>0x9C</c>).</summary>
    public const byte CtrlSequence = 0x9C;

    /// <summary>Octet stream including Start, Preamble/SFD, payload, FCS, and Terminate.</summary>
    public byte[] Data { get; set; }

    /// <summary>Per-octet XGMII control indicator (<c>txc</c>/<c>rxc</c>).</summary>
    public bool[] Ctrl { get; set; }

    /// <summary>Byte lane (0 or 4) in which <see cref="CtrlStart"/> was observed.</summary>
    public int StartLane { get; set; }

    /// <summary>Simulation timestamp (ps) at frame start.</summary>
    public ulong SimTimeStart { get; set; }

    /// <summary>Simulation timestamp (ps) when SFD (<c>0xD5</c>) was transferred.</summary>
    public ulong SimTimeSfd { get; set; }

    /// <summary>Simulation timestamp (ps) at frame terminate.</summary>
    public ulong SimTimeEnd { get; set; }

    /// <summary>Optional completion source resolved when transmission completes.</summary>
    public TaskCompletionSource<XgmiiFrame>? TxComplete { get; set; }

    /// <summary>Creates an <see cref="XgmiiFrame"/> from raw XGMII data and control arrays.</summary>
    public XgmiiFrame(byte[] data, bool[] ctrl, int startLane = 0, TaskCompletionSource<XgmiiFrame>? txComplete = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(ctrl);
        if (data.Length != ctrl.Length) throw new ArgumentException("Data and Ctrl lengths must match.");
        Data = (byte[])data.Clone();
        Ctrl = (bool[])ctrl.Clone();
        StartLane = startLane;
        TxComplete = txComplete;
    }

    /// <summary>Builds an <see cref="XgmiiFrame"/> with Start (<c>0xFB</c>), 6x<c>0x55</c> preamble, SFD (<c>0xD5</c>), payload, optional FCS, and Terminate (<c>0xFD</c>).</summary>
    public static XgmiiFrame FromPayload(
        ReadOnlySpan<byte> payload,
        bool padAndFcs = true,
        TaskCompletionSource<XgmiiFrame>? txComplete = null)
    {
        byte[] body;
        if (padAndFcs)
        {
            int paddedLen = Math.Max(60, payload.Length);
            body = new byte[paddedLen + 4];
            payload.CopyTo(body);
            uint fcs = EthernetFrame.ComputeCrc32(body.AsSpan(0, paddedLen));
            body[paddedLen] = (byte)(fcs & 0xFF);
            body[paddedLen + 1] = (byte)((fcs >> 8) & 0xFF);
            body[paddedLen + 2] = (byte)((fcs >> 16) & 0xFF);
            body[paddedLen + 3] = (byte)((fcs >> 24) & 0xFF);
        }
        else
        {
            body = payload.ToArray();
        }

        byte[] data = new byte[8 + body.Length + 1];
        bool[] ctrl = new bool[data.Length];
        data[0] = CtrlStart; ctrl[0] = true;
        for (int i = 1; i < 7; i++) data[i] = 0x55;
        data[7] = 0xD5;
        body.CopyTo(data, 8);
        data[^1] = CtrlTerminate; ctrl[^1] = true;
        return new XgmiiFrame(data, ctrl, txComplete: txComplete);
    }

    /// <summary>Verifies absence of XGMII error control characters and validates the IEEE 802.3 CRC-32 FCS.</summary>
    public bool CheckFcs()
    {
        for (int i = 0; i < Ctrl.Length; i++)
            if (Ctrl[i] && Data[i] == CtrlError) return false;
        int start = FindFrameBodyStart();
        int end = FindFrameBodyEnd(start);
        if (end - start < 64) return false;
        uint expected = EthernetFrame.ComputeCrc32(Data.AsSpan(start, end - start - 4));
        int fcsOff = end - 4;
        uint actual = (uint)(Data[fcsOff] | (Data[fcsOff + 1] << 8) | (Data[fcsOff + 2] << 16) | (Data[fcsOff + 3] << 24));
        return expected == actual;
    }

    /// <summary>Extracts the Ethernet frame body after SFD and Terminate, optionally verifying and stripping FCS.</summary>
    public byte[] GetPayload(bool stripFcs = true, bool validateFcs = true)
    {
        int start = FindFrameBodyStart();
        int end = FindFrameBodyEnd(start);
        if (stripFcs)
        {
            if (end - start < 4) throw new InvalidDataException("XGMII frame too short to contain FCS.");
            if (validateFcs && !CheckFcs()) throw new InvalidDataException("XGMII frame failed CRC-32 FCS or error check.");
            return Data.AsSpan(start, end - start - 4).ToArray();
        }
        return Data.AsSpan(start, end - start).ToArray();
    }

    int FindFrameBodyStart()
    {
        for (int i = 0; i < Data.Length && i < 16; i++)
            if (!Ctrl[i] && Data[i] == 0xD5) return i + 1;
        return 0;
    }

    int FindFrameBodyEnd(int start)
    {
        for (int i = start; i < Data.Length; i++)
            if (Ctrl[i] && Data[i] == CtrlTerminate) return i;
        return Data.Length;
    }
}

/// <summary>MAC-layer Ethernet frame supporting PTP timestamps and TX tag tracking (matching <c>cocotbext.eth.EthMacFrame</c>).</summary>
public sealed class EthMacFrame
{
    /// <summary>MAC payload bytes (destination MAC through payload, without preamble/SFD).</summary>
    public byte[] Data { get; set; }

    /// <summary>Error indicator (<c>tuser</c> bit 0).</summary>
    public bool Error { get; set; }

    /// <summary>User-assigned TX timestamp tag.</summary>
    public ulong TxTag { get; set; }

    /// <summary>Captured PTP hardware timestamp associated with this frame's SFD.</summary>
    public ulong PtpTimestamp { get; set; }

    /// <summary>Simulation timestamp (ps) at frame start.</summary>
    public ulong SimTimeStart { get; set; }

    /// <summary>Simulation timestamp (ps) at frame SFD.</summary>
    public ulong SimTimeSfd { get; set; }

    /// <summary>Simulation timestamp (ps) at frame end.</summary>
    public ulong SimTimeEnd { get; set; }

    /// <summary>Optional completion source resolved once frame transmission finishes.</summary>
    public TaskCompletionSource<EthMacFrame>? TxComplete { get; set; }

    /// <summary>Creates an <see cref="EthMacFrame"/> from MAC bytes.</summary>
    public EthMacFrame(byte[] data, bool error = false, ulong txTag = 0, ulong ptpTimestamp = 0, TaskCompletionSource<EthMacFrame>? txComplete = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        Data = (byte[])data.Clone();
        Error = error;
        TxTag = txTag;
        PtpTimestamp = ptpTimestamp;
        TxComplete = txComplete;
    }

    /// <summary>Creates an <see cref="EthMacFrame"/> from a payload span.</summary>
    public static EthMacFrame FromPayload(ReadOnlySpan<byte> payload, ulong txTag = 0, TaskCompletionSource<EthMacFrame>? txComplete = null)
        => new(payload.ToArray(), txTag: txTag, txComplete: txComplete);
}
