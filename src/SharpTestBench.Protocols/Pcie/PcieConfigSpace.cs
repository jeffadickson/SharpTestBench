using System.Buffers.Binary;

namespace SharpTestBench.Protocols.Pcie;

/// <summary>PCIe Base Address Register (BAR) type.</summary>
public enum BarType
{
    /// <summary>32-bit Memory BAR.</summary>
    Mem32,
    /// <summary>64-bit Memory BAR (occupies two consecutive BAR slots).</summary>
    Mem64,
    /// <summary>32-bit I/O Space BAR.</summary>
    Io
}

/// <summary>Descriptor and runtime allocation state of a single PCIe BAR.</summary>
public sealed class BarConfig
{
    /// <summary>Starting BAR register index (0..5).</summary>
    public int Index { get; init; }
    /// <summary>Address space type.</summary>
    public BarType Type { get; init; }
    /// <summary>True when memory space is prefetchable.</summary>
    public bool Prefetchable { get; init; }
    /// <summary>BAR aperture size in bytes (power of 2).</summary>
    public ulong Size { get; init; }
    /// <summary>Currently programmed base address assigned during enumeration.</summary>
    public ulong BaseAddress { get; set; }
    /// <summary>True when a sizing probe (<c>0xFFFFFFFF</c>) is currently latched.</summary>
    public bool SizingProbeActive { get; set; }
    /// <summary>Optional backing <see cref="Region"/> served automatically when this BAR receives Memory/IO TLPs.</summary>
    public Region? Backing { get; set; }
}

/// <summary>PCIe Command register flags (offset 0x04).</summary>
[Flags]
public enum PcieCommandFlags : ushort
{
    /// <summary>No access enabled.</summary>
    None = 0,
    /// <summary>I/O Space enable (bit 0).</summary>
    IoSpace = 1 << 0,
    /// <summary>Memory Space enable (bit 1).</summary>
    MemorySpace = 1 << 1,
    /// <summary>Bus Master enable (bit 2).</summary>
    BusMaster = 1 << 2,
    /// <summary>SERR# enable (bit 8).</summary>
    SerrEnable = 1 << 8,
    /// <summary>Interrupt Disable (bit 10).</summary>
    InterruptDisable = 1 << 10
}

/// <summary>Base class for PCIe standard and extended configuration space capabilities.</summary>
public abstract class PcieCapability
{
    /// <summary>Capability ID (8-bit for standard capabilities, 16-bit for extended capabilities).</summary>
    public ushort CapabilityId { get; }
    /// <summary>True if this capability resides in PCIe Extended Configuration Space (<c>0x100..0xFFF</c>).</summary>
    public bool IsExtended { get; }
    /// <summary>Byte offset inside the 4 KB configuration space where this capability starts.</summary>
    public int Offset { get; internal set; }
    /// <summary>Total byte length reserved in configuration space.</summary>
    public int LengthBytes { get; }

    /// <summary>Initializes capability metadata.</summary>
    protected PcieCapability(ushort id, bool isExtended, int lengthBytes)
    {
        CapabilityId = id;
        IsExtended = isExtended;
        LengthBytes = lengthBytes;
    }

    /// <summary>Serializes this capability into <paramref name="cfgSpace"/> starting at <see cref="Offset"/>.</summary>
    public abstract void SerializeTo(byte[] cfgSpace, int nextPointer);

    /// <summary>Synchronizes typed properties after a config write inside this capability.</summary>
    public virtual void OnConfigWritten(byte[] cfgSpace) { }
}

/// <summary>PCI Power Management Capability (ID 0x01).</summary>
public sealed class PmCapability : PcieCapability
{
    /// <summary>Creates a PCI Power Management capability.</summary>
    public PmCapability() : base(0x01, isExtended: false, lengthBytes: 8) { }

    /// <summary>Current power state (0=D0 .. 3=D3hot).</summary>
    public byte PowerState { get; set; }

    /// <inheritdoc />
    public override void SerializeTo(byte[] cfgSpace, int nextPointer)
    {
        cfgSpace[Offset] = (byte)CapabilityId;
        cfgSpace[Offset + 1] = (byte)nextPointer;
        BinaryPrimitives.WriteUInt16LittleEndian(cfgSpace.AsSpan(Offset + 2, 2), 0x0003); // PMC v1.2
        BinaryPrimitives.WriteUInt16LittleEndian(cfgSpace.AsSpan(Offset + 4, 2), (ushort)(PowerState & 0x3));
    }

    /// <inheritdoc />
    public override void OnConfigWritten(byte[] cfgSpace)
        => PowerState = (byte)(BinaryPrimitives.ReadUInt16LittleEndian(cfgSpace.AsSpan(Offset + 4, 2)) & 0x3);
}

/// <summary>Message Signaled Interrupts (MSI) Capability (ID 0x05, 64-bit capable with per-vector masking).</summary>
public sealed class MsiCapability : PcieCapability
{
    /// <summary>Creates a 64-bit MSI capability supporting up to <c>1 &lt;&lt; multiMessageCapable</c> vectors.</summary>
    public MsiCapability(byte multiMessageCapable = 0, bool perVectorMasking = true)
        : base(0x05, isExtended: false, lengthBytes: perVectorMasking ? 24 : 16)
    {
        MultiMessageCapable = (byte)(multiMessageCapable & 0x7);
        PerVectorMasking = perVectorMasking;
    }

    /// <summary>True when MSI generation is enabled by host software.</summary>
    public bool Enabled { get; set; }
    /// <summary>Log2 of supported vectors (0..5).</summary>
    public byte MultiMessageCapable { get; }
    /// <summary>Log2 of enabled vectors (0..5).</summary>
    public byte MultiMessageEnable { get; set; }
    /// <summary>Whether per-vector mask/pending bits are present.</summary>
    public bool PerVectorMasking { get; }
    /// <summary>Host-assigned 64-bit MSI target address.</summary>
    public ulong MessageAddress { get; set; }
    /// <summary>Host-assigned 16-bit MSI payload data.</summary>
    public ushort MessageData { get; set; }
    /// <summary>Per-vector mask bits.</summary>
    public uint MaskBits { get; set; }
    /// <summary>Per-vector pending bits.</summary>
    public uint PendingBits { get; set; }

    /// <inheritdoc />
    public override void SerializeTo(byte[] cfgSpace, int nextPointer)
    {
        cfgSpace[Offset] = (byte)CapabilityId;
        cfgSpace[Offset + 1] = (byte)nextPointer;
        ushort ctrl = (ushort)((Enabled ? 1 : 0)
            | ((MultiMessageCapable & 0x7) << 1)
            | ((MultiMessageEnable & 0x7) << 4)
            | (1 << 7) // 64-bit address capable
            | (PerVectorMasking ? (1 << 8) : 0));
        BinaryPrimitives.WriteUInt16LittleEndian(cfgSpace.AsSpan(Offset + 2, 2), ctrl);
        BinaryPrimitives.WriteUInt32LittleEndian(cfgSpace.AsSpan(Offset + 4, 4), (uint)(MessageAddress & 0xFFFFFFFFUL));
        BinaryPrimitives.WriteUInt32LittleEndian(cfgSpace.AsSpan(Offset + 8, 4), (uint)(MessageAddress >> 32));
        BinaryPrimitives.WriteUInt16LittleEndian(cfgSpace.AsSpan(Offset + 12, 2), MessageData);
        if (PerVectorMasking)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(cfgSpace.AsSpan(Offset + 16, 4), MaskBits);
            BinaryPrimitives.WriteUInt32LittleEndian(cfgSpace.AsSpan(Offset + 20, 4), PendingBits);
        }
    }

    /// <inheritdoc />
    public override void OnConfigWritten(byte[] cfgSpace)
    {
        ushort ctrl = BinaryPrimitives.ReadUInt16LittleEndian(cfgSpace.AsSpan(Offset + 2, 2));
        Enabled = (ctrl & 1) != 0;
        MultiMessageEnable = (byte)((ctrl >> 4) & 0x7);
        uint lo = BinaryPrimitives.ReadUInt32LittleEndian(cfgSpace.AsSpan(Offset + 4, 4));
        uint hi = BinaryPrimitives.ReadUInt32LittleEndian(cfgSpace.AsSpan(Offset + 8, 4));
        MessageAddress = ((ulong)hi << 32) | (lo & ~3UL);
        MessageData = BinaryPrimitives.ReadUInt16LittleEndian(cfgSpace.AsSpan(Offset + 12, 2));
        if (PerVectorMasking)
            MaskBits = BinaryPrimitives.ReadUInt32LittleEndian(cfgSpace.AsSpan(Offset + 16, 4));
    }
}

/// <summary>MSI-X Capability (ID 0x11) with backed vector Table and Pending Bit Array (PBA) memory regions.</summary>
public sealed class MsixCapability : PcieCapability
{
    /// <summary>Creates an MSI-X capability for <paramref name="tableSize"/> vectors located in <paramref name="tableBir"/> / <paramref name="pbaBir"/>.</summary>
    public MsixCapability(int tableSize = 8, int tableBir = 0, uint tableOffset = 0, int pbaBir = 0, uint pbaOffset = 0x1000)
        : base(0x11, isExtended: false, lengthBytes: 12)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(tableSize, 1);
        TableSize = tableSize;
        TableBir = tableBir;
        TableOffset = tableOffset;
        PbaBir = pbaBir;
        PbaOffset = pbaOffset;
        TableRegion = new MemoryRegion(tableSize * 16);
        PbaRegion = new MemoryRegion(Math.Max(8, ((tableSize + 63) / 64) * 8));
    }

    /// <summary>Number of MSI-X table entries.</summary>
    public int TableSize { get; }
    /// <summary>BAR index containing the MSI-X vector table.</summary>
    public int TableBir { get; }
    /// <summary>Byte offset of the MSI-X table within <see cref="TableBir"/>.</summary>
    public uint TableOffset { get; }
    /// <summary>BAR index containing the MSI-X Pending Bit Array.</summary>
    public int PbaBir { get; }
    /// <summary>Byte offset of the PBA within <see cref="PbaBir"/>.</summary>
    public uint PbaOffset { get; }
    /// <summary>MSI-X global enable flag.</summary>
    public bool Enabled { get; set; }
    /// <summary>MSI-X global function mask flag.</summary>
    public bool FunctionMask { get; set; }

    /// <summary>16-byte-per-entry MSI-X vector table (<c>addr_lo, addr_hi, data, vec_ctrl</c>).</summary>
    public MemoryRegion TableRegion { get; }

    /// <summary>MSI-X Pending Bit Array memory region.</summary>
    public MemoryRegion PbaRegion { get; }

    /// <summary>Programs vector entry <paramref name="index"/> in <see cref="TableRegion"/>.</summary>
    public void SetVector(int index, ulong messageAddress, uint messageData, bool masked = false)
    {
        if (index < 0 || index >= TableSize) throw new ArgumentOutOfRangeException(nameof(index));
        byte[] entry = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(0, 4), (uint)(messageAddress & 0xFFFFFFFFUL));
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(4, 4), (uint)(messageAddress >> 32));
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(8, 4), messageData);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(12, 4), masked ? 1U : 0U);
        TableRegion.WriteBytes((ulong)(index * 16), entry);
    }

    /// <summary>Reads vector entry <paramref name="index"/> from <see cref="TableRegion"/>.</summary>
    public (ulong Address, uint Data, bool Masked) GetVector(int index)
    {
        if (index < 0 || index >= TableSize) throw new ArgumentOutOfRangeException(nameof(index));
        byte[] entry = TableRegion.ReadBytes((ulong)(index * 16), 16);
        ulong addr = ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(entry.AsSpan(4, 4)) << 32)
                   | BinaryPrimitives.ReadUInt32LittleEndian(entry.AsSpan(0, 4));
        uint data = BinaryPrimitives.ReadUInt32LittleEndian(entry.AsSpan(8, 4));
        bool masked = (BinaryPrimitives.ReadUInt32LittleEndian(entry.AsSpan(12, 4)) & 1U) != 0;
        return (addr, data, masked);
    }

    /// <inheritdoc />
    public override void SerializeTo(byte[] cfgSpace, int nextPointer)
    {
        cfgSpace[Offset] = (byte)CapabilityId;
        cfgSpace[Offset + 1] = (byte)nextPointer;
        ushort ctrl = (ushort)(((TableSize - 1) & 0x7FF)
            | (FunctionMask ? (1 << 14) : 0)
            | (Enabled ? (1 << 15) : 0));
        BinaryPrimitives.WriteUInt16LittleEndian(cfgSpace.AsSpan(Offset + 2, 2), ctrl);
        BinaryPrimitives.WriteUInt32LittleEndian(cfgSpace.AsSpan(Offset + 4, 4), (TableOffset & ~7U) | (uint)(TableBir & 7));
        BinaryPrimitives.WriteUInt32LittleEndian(cfgSpace.AsSpan(Offset + 8, 4), (PbaOffset & ~7U) | (uint)(PbaBir & 7));
    }

    /// <inheritdoc />
    public override void OnConfigWritten(byte[] cfgSpace)
    {
        ushort ctrl = BinaryPrimitives.ReadUInt16LittleEndian(cfgSpace.AsSpan(Offset + 2, 2));
        FunctionMask = (ctrl & (1 << 14)) != 0;
        Enabled = (ctrl & (1 << 15)) != 0;
    }
}

/// <summary>PCI Express Capability Structure (ID 0x10) encoding MPS, MRRS, RCB, and link speed/width.</summary>
public sealed class PcieExpressCapability : PcieCapability
{
    /// <summary>Creates a PCIe Express capability structure.</summary>
    public PcieExpressCapability(
        byte devicePortType = 0, // 0 = Endpoint, 4 = Root Port, 5 = Upstream Switch, 6 = Downstream Switch
        PcieSpeed maxSpeed = PcieSpeed.Gen4,
        PcieWidth maxWidth = PcieWidth.X16,
        int maxPayloadSupported = 512)
        : base(0x10, isExtended: false, lengthBytes: 60)
    {
        DevicePortType = devicePortType;
        MaxLinkSpeed = maxSpeed;
        CurrentLinkSpeed = maxSpeed;
        MaxLinkWidth = maxWidth;
        CurrentLinkWidth = maxWidth;
        MaxPayloadSizeSupported = maxPayloadSupported;
    }

    /// <summary>PCIe Device/Port Type (0=Endpoint, 4=RootPort, 5=UpstreamSwitch, 6=DownstreamSwitch).</summary>
    public byte DevicePortType { get; }
    /// <summary>Maximum supported payload size in bytes (128..4096).</summary>
    public int MaxPayloadSizeSupported { get; }
    /// <summary>Programmed Maximum Payload Size in bytes (default 128).</summary>
    public int MaxPayloadSize { get; set; } = 128;
    /// <summary>Programmed Maximum Read Request Size in bytes (default 512).</summary>
    public int MaxReadRequestSize { get; set; } = 512;
    /// <summary>Read Completion Boundary in bytes (64 or 128).</summary>
    public int ReadCompletionBoundary { get; set; } = 64;
    /// <summary>Maximum supported link speed.</summary>
    public PcieSpeed MaxLinkSpeed { get; }
    /// <summary>Negotiated current link speed.</summary>
    public PcieSpeed CurrentLinkSpeed { get; set; }
    /// <summary>Maximum supported link width.</summary>
    public PcieWidth MaxLinkWidth { get; }
    /// <summary>Negotiated current link width.</summary>
    public PcieWidth CurrentLinkWidth { get; set; }

    static int EncodeSize(int bytes) => bytes switch { <= 128 => 0, 256 => 1, 512 => 2, 1024 => 3, 2048 => 4, _ => 5 };
    static int DecodeSize(int code) => 128 << Math.Clamp(code, 0, 5);

    /// <inheritdoc />
    public override void SerializeTo(byte[] cfgSpace, int nextPointer)
    {
        cfgSpace[Offset] = (byte)CapabilityId;
        cfgSpace[Offset + 1] = (byte)nextPointer;
        ushort pcieCaps = (ushort)(2 | ((DevicePortType & 0xF) << 4));
        BinaryPrimitives.WriteUInt16LittleEndian(cfgSpace.AsSpan(Offset + 2, 2), pcieCaps);
        uint devCap = (uint)EncodeSize(MaxPayloadSizeSupported);
        BinaryPrimitives.WriteUInt32LittleEndian(cfgSpace.AsSpan(Offset + 4, 4), devCap);
        ushort devCtrl = (ushort)((EncodeSize(MaxPayloadSize) << 5) | (EncodeSize(MaxReadRequestSize) << 12));
        BinaryPrimitives.WriteUInt16LittleEndian(cfgSpace.AsSpan(Offset + 8, 2), devCtrl);
        uint linkCap = (uint)(byte)MaxLinkSpeed | ((uint)(byte)MaxLinkWidth << 4);
        BinaryPrimitives.WriteUInt32LittleEndian(cfgSpace.AsSpan(Offset + 12, 4), linkCap);
        ushort linkCtrl = (ushort)(ReadCompletionBoundary >= 128 ? 0x0008 : 0);
        BinaryPrimitives.WriteUInt16LittleEndian(cfgSpace.AsSpan(Offset + 16, 2), linkCtrl);
        ushort linkStat = (ushort)((byte)CurrentLinkSpeed | ((byte)CurrentLinkWidth << 4) | (1 << 13));
        BinaryPrimitives.WriteUInt16LittleEndian(cfgSpace.AsSpan(Offset + 18, 2), linkStat);
    }

    /// <inheritdoc />
    public override void OnConfigWritten(byte[] cfgSpace)
    {
        ushort devCtrl = BinaryPrimitives.ReadUInt16LittleEndian(cfgSpace.AsSpan(Offset + 8, 2));
        MaxPayloadSize = Math.Min(MaxPayloadSizeSupported, DecodeSize((devCtrl >> 5) & 0x7));
        MaxReadRequestSize = DecodeSize((devCtrl >> 12) & 0x7);
        ushort linkCtrl = BinaryPrimitives.ReadUInt16LittleEndian(cfgSpace.AsSpan(Offset + 16, 2));
        ReadCompletionBoundary = (linkCtrl & 0x0008) != 0 ? 128 : 64;
    }
}

/// <summary>PCIe Advanced Error Reporting (AER) Extended Capability (ID 0x0001).</summary>
public sealed class AerCapability : PcieCapability
{
    /// <summary>Creates an AER extended capability.</summary>
    public AerCapability() : base(0x0001, isExtended: true, lengthBytes: 56) { }
    /// <summary>Uncorrectable error status bits.</summary>
    public uint UncorrectableErrorStatus { get; set; }
    /// <summary>Correctable error status bits.</summary>
    public uint CorrectableErrorStatus { get; set; }

    /// <inheritdoc />
    public override void SerializeTo(byte[] cfgSpace, int nextPointer)
    {
        uint hdr = (uint)CapabilityId | (1U << 16) | ((uint)(nextPointer & 0xFFF) << 20);
        BinaryPrimitives.WriteUInt32LittleEndian(cfgSpace.AsSpan(Offset, 4), hdr);
        BinaryPrimitives.WriteUInt32LittleEndian(cfgSpace.AsSpan(Offset + 4, 4), UncorrectableErrorStatus);
        BinaryPrimitives.WriteUInt32LittleEndian(cfgSpace.AsSpan(Offset + 16, 4), CorrectableErrorStatus);
    }

    /// <inheritdoc />
    public override void OnConfigWritten(byte[] cfgSpace)
    {
        UncorrectableErrorStatus = BinaryPrimitives.ReadUInt32LittleEndian(cfgSpace.AsSpan(Offset + 4, 4));
        CorrectableErrorStatus = BinaryPrimitives.ReadUInt32LittleEndian(cfgSpace.AsSpan(Offset + 16, 4));
    }
}

/// <summary>PCIe Single Root I/O Virtualization (SR-IOV) Extended Capability (ID 0x0010).</summary>
public sealed class SriovCapability : PcieCapability
{
    /// <summary>Creates an SR-IOV extended capability.</summary>
    public SriovCapability(ushort totalVfs = 4) : base(0x0010, isExtended: true, lengthBytes: 64) => TotalVfs = totalVfs;
    /// <summary>Total supported virtual functions.</summary>
    public ushort TotalVfs { get; }
    /// <summary>Configured active virtual functions.</summary>
    public ushort NumVfs { get; set; }
    /// <summary>VF Enable bit.</summary>
    public bool VfEnable { get; set; }

    /// <inheritdoc />
    public override void SerializeTo(byte[] cfgSpace, int nextPointer)
    {
        uint hdr = (uint)CapabilityId | (1U << 16) | ((uint)(nextPointer & 0xFFF) << 20);
        BinaryPrimitives.WriteUInt32LittleEndian(cfgSpace.AsSpan(Offset, 4), hdr);
        BinaryPrimitives.WriteUInt16LittleEndian(cfgSpace.AsSpan(Offset + 8, 2), (ushort)(VfEnable ? 1 : 0));
        BinaryPrimitives.WriteUInt16LittleEndian(cfgSpace.AsSpan(Offset + 12, 2), TotalVfs);
        BinaryPrimitives.WriteUInt16LittleEndian(cfgSpace.AsSpan(Offset + 14, 2), TotalVfs);
        BinaryPrimitives.WriteUInt16LittleEndian(cfgSpace.AsSpan(Offset + 16, 2), NumVfs);
    }

    /// <inheritdoc />
    public override void OnConfigWritten(byte[] cfgSpace)
    {
        VfEnable = (BinaryPrimitives.ReadUInt16LittleEndian(cfgSpace.AsSpan(Offset + 8, 2)) & 1) != 0;
        NumVfs = BinaryPrimitives.ReadUInt16LittleEndian(cfgSpace.AsSpan(Offset + 16, 2));
    }
}

/// <summary>PCIe Resizable BAR Extended Capability (ID 0x0015).</summary>
public sealed class ResizableBarCapability : PcieCapability
{
    /// <summary>Creates a Resizable BAR extended capability.</summary>
    public ResizableBarCapability(int barIndex = 0, uint sizeMask = 0x001F_FFF0U) : base(0x0015, isExtended: true, lengthBytes: 12)
    {
        BarIndex = barIndex;
        SupportedSizeMask = sizeMask;
    }
    /// <summary>Target BAR index.</summary>
    public int BarIndex { get; }
    /// <summary>Supported BAR size bitmap.</summary>
    public uint SupportedSizeMask { get; }
    /// <summary>Selected BAR size log2(MB).</summary>
    public int SelectedBarSizeCode { get; set; }

    /// <inheritdoc />
    public override void SerializeTo(byte[] cfgSpace, int nextPointer)
    {
        uint hdr = (uint)CapabilityId | (1U << 16) | ((uint)(nextPointer & 0xFFF) << 20);
        BinaryPrimitives.WriteUInt32LittleEndian(cfgSpace.AsSpan(Offset, 4), hdr);
        BinaryPrimitives.WriteUInt32LittleEndian(cfgSpace.AsSpan(Offset + 4, 4), SupportedSizeMask);
        BinaryPrimitives.WriteUInt32LittleEndian(cfgSpace.AsSpan(Offset + 8, 4), (uint)((BarIndex & 7) | (1 << 5) | ((SelectedBarSizeCode & 0x1F) << 8)));
    }

    /// <inheritdoc />
    public override void OnConfigWritten(byte[] cfgSpace)
        => SelectedBarSizeCode = (int)((BinaryPrimitives.ReadUInt32LittleEndian(cfgSpace.AsSpan(Offset + 8, 4)) >> 8) & 0x1FU);
}

/// <summary>Full 4 KB PCI Express Type 0 (Endpoint) / Type 1 (Bridge) Configuration Space model with BAR sizing and capabilities linked lists.</summary>
public sealed class PcieConfigSpace
{
    readonly byte[] data = new byte[4096];
    readonly List<PcieCapability> capabilities = [];
    readonly BarConfig?[] bars = new BarConfig?[6];

    /// <summary>Creates a 4 KB PCIe configuration space.</summary>
    public PcieConfigSpace(
        ushort vendorId = 0x1234,
        ushort deviceId = 0x5678,
        byte revisionId = 0x01,
        uint classCode = 0x020000,
        bool isType1Bridge = false,
        bool multiFunction = false)
    {
        IsType1Bridge = isType1Bridge;
        VendorId = vendorId;
        DeviceId = deviceId;
        RevisionId = revisionId;
        ClassCode = classCode;
        HeaderType = (byte)((isType1Bridge ? 1 : 0) | (multiFunction ? 0x80 : 0));
        data[0x3D] = 1; // INTA#
    }

    /// <summary>True for Type 1 Switch/Root-Port bridge config space; false for Type 0 Endpoint.</summary>
    public bool IsType1Bridge { get; }

    /// <summary>Registered BAR descriptors (slots 0..5).</summary>
    public IReadOnlyList<BarConfig?> Bars => bars;

    /// <summary>Registered standard and extended capabilities.</summary>
    public IReadOnlyList<PcieCapability> Capabilities => capabilities;

    /// <summary>Vendor ID (offset 0x00).</summary>
    public ushort VendorId
    {
        get => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0x00, 2));
        set => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x00, 2), value);
    }

    /// <summary>Device ID (offset 0x02).</summary>
    public ushort DeviceId
    {
        get => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0x02, 2));
        set => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x02, 2), value);
    }

    /// <summary>Command register (offset 0x04).</summary>
    public PcieCommandFlags Command
    {
        get => (PcieCommandFlags)BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0x04, 2));
        set => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x04, 2), (ushort)value);
    }

    /// <summary>Status register (offset 0x06).</summary>
    public ushort Status
    {
        get => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0x06, 2));
        set => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x06, 2), value);
    }

    /// <summary>Revision ID (offset 0x08).</summary>
    public byte RevisionId { get => data[0x08]; set => data[0x08] = value; }

    /// <summary>24-bit Class Code (offset 0x09..0x0B).</summary>
    public uint ClassCode
    {
        get => (uint)(data[0x09] | (data[0x0A] << 8) | (data[0x0B] << 16));
        set { data[0x09] = (byte)value; data[0x0A] = (byte)(value >> 8); data[0x0B] = (byte)(value >> 16); }
    }

    /// <summary>Header Type byte (offset 0x0E).</summary>
    public byte HeaderType { get => data[0x0E]; set => data[0x0E] = value; }

    /// <summary>Type 1 Bridge Primary Bus Number (offset 0x18).</summary>
    public byte PrimaryBus { get => data[0x18]; set => data[0x18] = value; }
    /// <summary>Type 1 Bridge Secondary Bus Number (offset 0x19).</summary>
    public byte SecondaryBus { get => data[0x19]; set => data[0x19] = value; }
    /// <summary>Type 1 Bridge Subordinate Bus Number (offset 0x1A).</summary>
    public byte SubordinateBus { get => data[0x1A]; set => data[0x1A] = value; }

    /// <summary>Type 1 Bridge 32-bit I/O window base.</summary>
    public uint IoBase { get => PcieCore.__default.DecodeIoBase4Kb(data[0x1C], BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0x30, 2))); set { data[0x1C] = (byte)((value >> 8) & 0xF0 | 1); BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x30, 2), (ushort)(value >> 16)); } }

    /// <summary>Type 1 Bridge 32-bit I/O window limit.</summary>
    public uint IoLimit { get => PcieCore.__default.DecodeIoLimit4Kb(data[0x1D], BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0x32, 2))); set { data[0x1D] = (byte)((value >> 8) & 0xF0 | 1); BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x32, 2), (ushort)(value >> 16)); } }

    /// <summary>Type 1 Bridge Non-Prefetchable Memory window base.</summary>
    public uint MemBase { get => PcieCore.__default.DecodeMemBase1Mb(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0x20, 2))); set => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x20, 2), (ushort)((value >> 16) & 0xFFF0)); }

    /// <summary>Type 1 Bridge Non-Prefetchable Memory window limit.</summary>
    public uint MemLimit { get => PcieCore.__default.DecodeMemLimit1Mb(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0x22, 2))); set => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x22, 2), (ushort)((value >> 16) & 0xFFF0)); }

    /// <summary>Type 1 Bridge 64-bit Prefetchable Memory window base.</summary>
    public ulong PrefetchMemBase
    {
        get => ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0x28, 4)) << 32)
             | ((ulong)(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0x24, 2)) & 0xFFF0) << 16);
        set
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x24, 2), (ushort)(((value >> 16) & 0xFFF0) | 1));
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x28, 4), (uint)(value >> 32));
        }
    }

    /// <summary>Type 1 Bridge 64-bit Prefetchable Memory window limit.</summary>
    public ulong PrefetchMemLimit
    {
        get => ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0x2C, 4)) << 32)
             | ((ulong)(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0x26, 2)) & 0xFFF0) << 16) | 0xFFFFFUL;
        set
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x26, 2), (ushort)(((value >> 16) & 0xFFF0) | 1));
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x2C, 4), (uint)(value >> 32));
        }
    }

    /// <summary>Configures a BAR slot (0..5; 64-bit BARs occupy <paramref name="index"/> and <paramref name="index"/>+1).</summary>
    public BarConfig RegisterBar(int index, ulong size, BarType type = BarType.Mem32, bool prefetchable = false, Region? backing = null)
    {
        int maxBars = IsType1Bridge ? 2 : 6;
        if (index < 0 || index >= maxBars) throw new ArgumentOutOfRangeException(nameof(index));
        if (type == BarType.Mem64 && index + 1 >= maxBars) throw new ArgumentException("64-bit BAR requires two consecutive slots.");
        ArgumentOutOfRangeException.ThrowIfZero(size);
        var cfg = new BarConfig
        {
            Index = index,
            Type = type,
            Prefetchable = prefetchable,
            Size = size,
            Backing = backing ?? (size <= int.MaxValue ? new MemoryRegion((int)size) : new SparseMemoryRegion(size))
        };
        bars[index] = cfg;
        if (type == BarType.Mem64) bars[index + 1] = cfg;
        SyncBarRegisters();
        return cfg;
    }

    /// <summary>Registers a standard or extended capability and rebuilds the config space capability linked lists.</summary>
    public T RegisterCapability<T>(T capability) where T : PcieCapability
    {
        ArgumentNullException.ThrowIfNull(capability);
        capabilities.Add(capability);
        RebuildCapabilities();
        return capability;
    }

    /// <summary>Retrieves the first registered capability of type <typeparamref name="T"/>, or null if absent.</summary>
    public T? GetCapability<T>() where T : PcieCapability => capabilities.OfType<T>().FirstOrDefault();

    /// <summary>Reads a 32-bit configuration DW at index <paramref name="regIndex"/> (0..1023).</summary>
    public uint ReadDword(int regIndex)
    {
        if (regIndex < 0 || regIndex >= 1024) throw new ArgumentOutOfRangeException(nameof(regIndex));
        int barStart = 4;
        int barCount = IsType1Bridge ? 2 : 6;
        if (regIndex >= barStart && regIndex < barStart + barCount)
        {
            int bi = regIndex - barStart;
            var bar = bars[bi];
            if (bar is null) return 0;
            bool isHigh = bar.Type == BarType.Mem64 && bar.Index == bi - 1;
            if (bar.SizingProbeActive)
            {
                ulong mask = ~(bar.Size - 1UL);
                if (bar.Type == BarType.Io) return (uint)((mask & 0xFFFFFFFCUL) | 1UL);
                if (isHigh) return (uint)(mask >> 32);
                uint flags = (bar.Type == BarType.Mem64 ? 0x4U : 0U) | (bar.Prefetchable ? 0x8U : 0U);
                return (uint)((mask & 0xFFFFFFF0UL) | flags);
            }
            if (isHigh) return (uint)(bar.BaseAddress >> 32);
            if (bar.Type == BarType.Io) return (uint)((bar.BaseAddress & 0xFFFFFFFCUL) | 1UL);
            uint baseFlags = (bar.Type == BarType.Mem64 ? 0x4U : 0U) | (bar.Prefetchable ? 0x8U : 0U);
            return (uint)((bar.BaseAddress & 0xFFFFFFF0UL) | baseFlags);
        }
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(regIndex * 4, 4));
    }

    /// <summary>Writes a 32-bit configuration DW at index <paramref name="regIndex"/> respecting <paramref name="byteEnable"/> and BAR probing.</summary>
    public void WriteDword(int regIndex, uint value, byte byteEnable = 0xF)
    {
        if (regIndex < 0 || regIndex >= 1024) throw new ArgumentOutOfRangeException(nameof(regIndex));
        int offset = regIndex * 4;
        uint cur = ReadDword(regIndex);
        uint merged = cur;
        for (int b = 0; b < 4; b++)
        {
            if (((byteEnable >> b) & 1) != 0)
            {
                uint mask = 0xFFU << (b * 8);
                merged = (merged & ~mask) | (value & mask);
            }
        }

        // Read-only ID registers.
        if (regIndex == 0 || regIndex == 2) return;

        int barStart = 4;
        int barCount = IsType1Bridge ? 2 : 6;
        if (regIndex >= barStart && regIndex < barStart + barCount)
        {
            int bi = regIndex - barStart;
            var bar = bars[bi];
            if (bar is null) return;
            if (value == 0xFFFFFFFFU && byteEnable == 0xF)
            {
                bar.SizingProbeActive = true;
                return;
            }
            bar.SizingProbeActive = false;
            bool isHigh = bar.Type == BarType.Mem64 && bar.Index == bi - 1;
            if (isHigh)
                bar.BaseAddress = (bar.BaseAddress & 0xFFFFFFFFUL) | ((ulong)merged << 32);
            else
            {
                ulong lowMask = bar.Type == BarType.Io ? ~(bar.Size - 1UL) & 0xFFFFFFFCUL : ~(bar.Size - 1UL) & 0xFFFFFFF0UL;
                bar.BaseAddress = (bar.BaseAddress & ~0xFFFFFFFFUL) | (merged & lowMask);
            }
            SyncBarRegisters();
            return;
        }

        // Command + RW1C Status at DW 1.
        if (regIndex == 1)
        {
            ushort cmd = (ushort)(merged & 0xFFFFU);
            ushort statClear = (ushort)(merged >> 16);
            Command = (PcieCommandFlags)cmd;
            Status = (ushort)(Status & ~statClear);
            return;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset, 4), merged);
        foreach (var cap in capabilities)
        {
            if (offset >= cap.Offset && offset < cap.Offset + cap.LengthBytes)
            {
                cap.OnConfigWritten(data);
                cap.SerializeTo(data, GetNextPointer(cap));
            }
        }
    }

    int GetNextPointer(PcieCapability cap)
    {
        var sameList = capabilities.Where(c => c.IsExtended == cap.IsExtended).ToList();
        int idx = sameList.IndexOf(cap);
        return idx >= 0 && idx + 1 < sameList.Count ? sameList[idx + 1].Offset : 0;
    }

    void SyncBarRegisters()
    {
        int barCount = IsType1Bridge ? 2 : 6;
        for (int bi = 0; bi < barCount; bi++)
        {
            var bar = bars[bi];
            uint val = 0;
            if (bar is not null)
            {
                bool isHigh = bar.Type == BarType.Mem64 && bar.Index == bi - 1;
                if (isHigh) val = (uint)(bar.BaseAddress >> 32);
                else if (bar.Type == BarType.Io) val = (uint)((bar.BaseAddress & 0xFFFFFFFCUL) | 1UL);
                else
                {
                    uint flags = (bar.Type == BarType.Mem64 ? 0x4U : 0U) | (bar.Prefetchable ? 0x8U : 0U);
                    val = (uint)((bar.BaseAddress & 0xFFFFFFF0UL) | flags);
                }
            }
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((4 + bi) * 4, 4), val);
        }
    }

    void RebuildCapabilities()
    {
        var std = capabilities.Where(c => !c.IsExtended).ToList();
        var ext = capabilities.Where(c => c.IsExtended).ToList();

        if (std.Count > 0)
        {
            Status |= 0x0010; // Capabilities List present
            int pos = 0x40;
            for (int i = 0; i < std.Count; i++)
            {
                std[i].Offset = pos;
                pos = (pos + std[i].LengthBytes + 3) & ~3;
            }
            data[0x34] = (byte)std[0].Offset;
            for (int i = 0; i < std.Count; i++)
                std[i].SerializeTo(data, i + 1 < std.Count ? std[i + 1].Offset : 0);
        }

        if (ext.Count > 0)
        {
            int pos = 0x100;
            for (int i = 0; i < ext.Count; i++)
            {
                ext[i].Offset = pos;
                pos = (pos + ext[i].LengthBytes + 3) & ~3;
            }
            for (int i = 0; i < ext.Count; i++)
                ext[i].SerializeTo(data, i + 1 < ext.Count ? ext[i + 1].Offset : 0);
        }
    }
}
