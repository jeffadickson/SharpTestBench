using System.Numerics;

namespace SharpTestBench.Protocols;

/// <summary>Pin bundle for an AMBA APB3/APB4 master interface.</summary>
public sealed record ApbPins<WAddr, WData>(
    IProtocolClock Clock,
    IBitPin PSel, IBitPin PEnable, IBitPin PWrite,
    IVectorPin<WAddr> PAddr, IVectorPin<WData> PWData, IVectorPin<WData> PRData,
    IBitPin PReady, IBitPin? PSlvErr = null)
    where WAddr : struct, IWidth
    where WData : struct, IWidth;

/// <summary>Typed AMBA APB3/APB4 master BFM implementing SETUP and ACCESS phases with <c>PREADY</c> wait states.</summary>
public sealed class ApbMaster<WAddr, WData>
    where WAddr : struct, IWidth
    where WData : struct, IWidth
{
    readonly ApbPins<WAddr, WData> pins;

    /// <summary>Create an APB master bound to <paramref name="pins"/>.</summary>
    public ApbMaster(ApbPins<WAddr, WData> pins)
    {
        ArgumentNullException.ThrowIfNull(pins);
        this.pins = pins;
    }

    /// <summary>Execute a single APB write transfer; returns true when <c>PSLVERR</c> was asserted.</summary>
    public async Task<bool> WriteAsync(UInt<WAddr> address, UInt<WData> data, CancellationToken cancellation = default)
    {
        pins.PAddr.Write(address);
        pins.PWData.Write(data);
        pins.PWrite.Write(true);
        pins.PSel.Write(true);
        pins.PEnable.Write(false);
        await pins.Clock.RisingEdgeAsync(cancellation);

        pins.PEnable.Write(true);
        bool err;
        while (true)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (pins.PReady.Read())
            {
                err = pins.PSlvErr?.Read() ?? false;
                break;
            }
        }
        pins.PSel.Write(false);
        pins.PEnable.Write(false);
        return err;
    }

    /// <summary>Execute a single APB read transfer; returns the read value and <c>PSLVERR</c> flag.</summary>
    public async Task<(UInt<WData> Data, bool SlaveError)> ReadAsync(UInt<WAddr> address, CancellationToken cancellation = default)
    {
        pins.PAddr.Write(address);
        pins.PWrite.Write(false);
        pins.PSel.Write(true);
        pins.PEnable.Write(false);
        await pins.Clock.RisingEdgeAsync(cancellation);

        pins.PEnable.Write(true);
        UInt<WData> data;
        bool err;
        while (true)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (pins.PReady.Read())
            {
                data = pins.PRData.Read();
                err = pins.PSlvErr?.Read() ?? false;
                break;
            }
        }
        pins.PSel.Write(false);
        pins.PEnable.Write(false);
        return (data, err);
    }
}

/// <summary>Arbitrary-width AMBA APB3/APB4 bus bundle with <c>PSTRB</c>, <c>PPROT</c>, <c>PSLVERR</c>, reset, and <c>FromPrefix</c> discovery.</summary>
public sealed class ApbBus
{
    /// <summary>Shared APB clock (<c>PCLK</c>).</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Optional reset (<c>PRESETn</c>/<c>rst</c>).</summary>
    public IBitPin? Reset { get; init; }
    /// <summary>True when <see cref="Reset"/> is active-high.</summary>
    public bool ResetActiveHigh { get; init; }

    /// <summary>Select (<c>PSEL</c>).</summary>
    public required IBitPin PSel { get; init; }
    /// <summary>Enable (<c>PENABLE</c>).</summary>
    public required IBitPin PEnable { get; init; }
    /// <summary>Write direction (<c>PWRITE</c>).</summary>
    public required IBitPin PWrite { get; init; }
    /// <summary>Address (<c>PADDR</c>).</summary>
    public required IWideVectorPin PAddr { get; init; }
    /// <summary>Write data (<c>PWDATA</c>).</summary>
    public required IWideVectorPin PWData { get; init; }
    /// <summary>Read data (<c>PRDATA</c>).</summary>
    public required IWideVectorPin PRData { get; init; }
    /// <summary>Optional slave ready (<c>PREADY</c>; null assumes zero wait states).</summary>
    public IBitPin? PReady { get; init; }
    /// <summary>Optional slave error (<c>PSLVERR</c>).</summary>
    public IBitPin? PSlvErr { get; init; }
    /// <summary>Optional APB4 byte write strobes (<c>PSTRB</c>).</summary>
    public IWideVectorPin? PStrb { get; init; }
    /// <summary>Optional APB4 protection attributes (<c>PPROT</c>).</summary>
    public IWideVectorPin? PProt { get; init; }

    /// <summary>Data bus width in bytes.</summary>
    public int BusBytes => Math.Max(1, PWData.Width / 8);

    /// <summary>True when <see cref="Reset"/> is asserted.</summary>
    public bool IsInReset => Reset is not null && (Reset.Read() == ResetActiveHigh);

    /// <summary>Auto-wires an <see cref="ApbBus"/> using <paramref name="resolver"/> and <paramref name="prefix"/>.</summary>
    public static ApbBus FromPrefix(IPinResolver resolver, IProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(clock);
        IBitPin? rst = reset ?? resolver.OptionalBit(prefix, "presetn", "rst_n", "reset_n", "rst", "reset");
        return new ApbBus
        {
            Clock = clock,
            Reset = rst,
            ResetActiveHigh = resetActiveHigh,
            PSel = resolver.RequireBit(prefix, "psel"),
            PEnable = resolver.RequireBit(prefix, "penable"),
            PWrite = resolver.RequireBit(prefix, "pwrite"),
            PAddr = resolver.RequireWide(prefix, "paddr"),
            PWData = resolver.RequireWide(prefix, "pwdata"),
            PRData = resolver.RequireWide(prefix, "prdata"),
            PReady = resolver.OptionalBit(prefix, "pready"),
            PSlvErr = resolver.OptionalBit(prefix, "pslverr"),
            PStrb = resolver.OptionalWide(prefix, "pstrb"),
            PProt = resolver.OptionalWide(prefix, "pprot")
        };
    }

    /// <summary>Auto-wires an <see cref="ApbBus"/> from a live HDL <see cref="HdlObject"/> scope.</summary>
    public static ApbBus FromPrefix(HdlObject scope, IProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
        => FromPrefix(new HdlPinResolver(scope), clock, prefix, reset, resetActiveHigh);

    /// <summary>Auto-wires an <see cref="ApbBus"/> from a <see cref="DirectSimSession"/>.</summary>
    public static ApbBus FromPrefix(DirectSimSession session, DirectProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
        => FromPrefix(new DirectPinResolver(session, clock), clock, prefix, reset, resetActiveHigh);
}

/// <summary>Observed APB3/APB4 transaction recorded by <see cref="ApbMonitor"/>.</summary>
public sealed record ApbObservedTransaction(bool IsWrite, ulong Address, byte[] Data, ulong Strobe, byte Prot, bool SlaveError, ulong SimTimePs);

/// <summary>Wide AMBA APB3/APB4 master BFM implementing <see cref="IMemoryInterface"/> with byte strobes and protection attributes.</summary>
public sealed class ApbWideMaster : MemoryInterfaceBase
{
    readonly ApbBus bus;
    readonly int busBytes;

    /// <summary>Creates a wide APB master bound to <paramref name="bus"/>.</summary>
    public ApbWideMaster(ApbBus bus)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        busBytes = bus.BusBytes;
        this.bus.PSel.Write(false);
        this.bus.PEnable.Write(false);
        this.bus.PWrite.Write(false);
    }

    /// <inheritdoc />
    public override ulong Size => bus.PAddr.Width >= 64 ? ulong.MaxValue : (1UL << bus.PAddr.Width);

    /// <summary>Executes a single APB write transfer with explicit strobe and protection attributes.</summary>
    public async Task<bool> WriteWordTransferAsync(ulong address, ReadOnlyMemory<byte> word, ulong strobe, byte prot = 0, CancellationToken ct = default)
    {
        bus.PAddr.WriteUInt64(address);
        var padded = new byte[busBytes];
        word.Span[..Math.Min(busBytes, word.Length)].CopyTo(padded);
        bus.PWData.WriteBytes(padded);
        bus.PStrb?.WriteUInt64(strobe);
        bus.PProt?.WriteUInt64(prot);
        bus.PWrite.Write(true);
        bus.PSel.Write(true);
        bus.PEnable.Write(false);
        await bus.Clock.RisingEdgeAsync(ct);

        bus.PEnable.Write(true);
        bool err;
        while (true)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (bus.PReady is null || bus.PReady.Read())
            {
                err = bus.PSlvErr?.Read() ?? false;
                break;
            }
        }
        bus.PSel.Write(false);
        bus.PEnable.Write(false);
        return err;
    }

    /// <summary>Executes a single APB read transfer with protection attributes.</summary>
    public async Task<(byte[] Data, bool SlaveError)> ReadWordTransferAsync(ulong address, byte prot = 0, CancellationToken ct = default)
    {
        bus.PAddr.WriteUInt64(address);
        bus.PProt?.WriteUInt64(prot);
        bus.PStrb?.WriteUInt64(0);
        bus.PWrite.Write(false);
        bus.PSel.Write(true);
        bus.PEnable.Write(false);
        await bus.Clock.RisingEdgeAsync(ct);

        bus.PEnable.Write(true);
        byte[] data = new byte[busBytes];
        bool err;
        while (true)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (bus.PReady is null || bus.PReady.Read())
            {
                bus.PRData.ReadBytes(data);
                err = bus.PSlvErr?.Read() ?? false;
                break;
            }
        }
        bus.PSel.Write(false);
        bus.PEnable.Write(false);
        return (data, err);
    }

    /// <inheritdoc />
    public override async Task<byte[]> ReadAsync(ulong address, int length, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (length == 0) return [];
        byte[] dst = new byte[length];
        int pos = 0;
        ulong cur = address;
        while (pos < length)
        {
            ulong aligned = (cur / (ulong)busBytes) * (ulong)busBytes;
            int startLane = (int)(cur - aligned);
            int take = Math.Min(length - pos, busBytes - startLane);
            var (word, err) = await ReadWordTransferAsync(aligned, 0, ct);
            if (err) throw new InvalidOperationException($"APB PSLVERR during read at 0x{aligned:X}.");
            word.AsSpan(startLane, take).CopyTo(dst.AsSpan(pos, take));
            pos += take;
            cur += (ulong)take;
        }
        return dst;
    }

    /// <inheritdoc />
    public override async Task WriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        if (data.IsEmpty) return;
        int pos = 0;
        ulong cur = address;
        while (pos < data.Length)
        {
            ulong aligned = (cur / (ulong)busBytes) * (ulong)busBytes;
            int startLane = (int)(cur - aligned);
            byte[] word = new byte[busBytes];
            ulong strb = 0;
            for (int lane = startLane; lane < busBytes && pos < data.Length; lane++)
            {
                word[lane] = data.Span[pos++];
                strb |= 1UL << lane;
                cur++;
            }
            bool err = await WriteWordTransferAsync(aligned, word, strb, 0, ct);
            if (err) throw new InvalidOperationException($"APB PSLVERR during write at 0x{aligned:X}.");
        }
    }
}

/// <summary>AMBA APB3/APB4 slave responder supporting wait states, byte strobes, error injection, and <see cref="Region"/> targets.</summary>
public class ApbSlave
{
    readonly ApbBus bus;
    readonly int busBytes;

    /// <summary>Backing memory or address-space target.</summary>
    public Region Target { get; set; }

    /// <summary>Wait-state pause generator controlling <c>PREADY</c> during ACCESS phase.</summary>
    public PauseGenerator WaitStates { get; set; } = PauseGenerator.Never;

    /// <summary>Optional error injection callback receiving <c>(address, isWrite)</c>.</summary>
    public Func<ulong, bool, bool>? ErrorInjector { get; set; }

    /// <summary>Creates an APB slave bound to <paramref name="bus"/>.</summary>
    public ApbSlave(ApbBus bus, Region? target = null)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        busBytes = bus.BusBytes;
        Target = target ?? new SparseMemoryRegion();
        this.bus.PReady?.Write(false);
        this.bus.PSlvErr?.Write(false);
    }

    /// <summary>Serves APB transfers until <paramref name="ct"/> is cancelled.</summary>
    public async Task ServeAsync(CancellationToken ct)
    {
        ulong waitCycle = 0;
        while (!ct.IsCancellationRequested)
        {
            if (bus.IsInReset)
            {
                bus.PReady?.Write(false);
                bus.PSlvErr?.Write(false);
                await bus.Clock.RisingEdgeAsync(ct);
                continue;
            }

            if (bus.PSel.Read() && bus.PEnable.Read())
            {
                bool ready = !WaitStates.ShouldPause(waitCycle++);
                bus.PReady?.Write(ready);
                if (ready)
                {
                    ulong addr = (bus.PAddr.ReadUInt64() / (ulong)busBytes) * (ulong)busBytes;
                    bool write = bus.PWrite.Read();
                    bool err = ErrorInjector?.Invoke(addr, write) ?? false;
                    bus.PSlvErr?.Write(err);
                    if (!err)
                    {
                        if (write)
                        {
                            byte[] d = new byte[busBytes];
                            bus.PWData.ReadBytes(d);
                            ulong strb = bus.PStrb?.ReadUInt64() ?? ((busBytes >= 64) ? ulong.MaxValue : (1UL << busBytes) - 1UL);
                            for (int lane = 0; lane < busBytes; lane++)
                            {
                                if (((strb >> lane) & 1UL) != 0)
                                    await Target.WriteAsync(addr + (ulong)lane, new[] { d[lane] }, ct);
                            }
                        }
                        else
                        {
                            byte[] r = await Target.ReadAsync(addr, busBytes, ct);
                            bus.PRData.WriteBytes(r);
                        }
                    }
                }
            }
            else
            {
                bus.PReady?.Write(false);
                bus.PSlvErr?.Write(false);
            }

            await bus.Clock.RisingEdgeAsync(ct);
        }
    }
}

/// <summary>AMBA APB3/APB4 RAM model wrapping <see cref="ApbSlave"/> with backdoor read/write and hex dump helpers.</summary>
public class ApbRam : ApbSlave
{
    /// <summary>Creates an APB RAM bound to <paramref name="bus"/> and optional shared <paramref name="memory"/>.</summary>
    public ApbRam(ApbBus bus, Region? memory = null) : base(bus, memory ?? new SparseMemoryRegion()) { }

    /// <summary>Creates an APB RAM of <paramref name="size"/> bytes.</summary>
    public ApbRam(ApbBus bus, ulong size) : base(bus, new SparseMemoryRegion(size)) { }

    /// <summary>Backdoor read into the RAM backing store.</summary>
    public byte[] Read(ulong address, int length) => Target.ReadBytes(address, length);

    /// <summary>Backdoor write into the RAM backing store.</summary>
    public void Write(ulong address, ReadOnlySpan<byte> data) => Target.WriteBytes(address, data);

    /// <summary>Formats a hex dump of the RAM backing store.</summary>
    public string HexDump(ulong address, int length, string prefix = "APB") => Target.HexDump(address, length, prefix);
}

/// <summary>Passive APB3/APB4 bus monitor verifying SETUP→ACCESS phase transitions and recording transfers.</summary>
public sealed class ApbMonitor
{
    readonly ApbBus bus;
    readonly List<ApbObservedTransaction> observed = [];

    /// <summary>Creates a passive APB monitor bound to <paramref name="bus"/>.</summary>
    public ApbMonitor(ApbBus bus) =>
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));

    /// <summary>Observed completed APB transfers.</summary>
    public IReadOnlyList<ApbObservedTransaction> ObservedTransactions => observed;

    /// <summary>Event raised on each completed APB transfer.</summary>
    public event Action<ApbObservedTransaction>? TransactionObserved;

    /// <summary>Monitors the APB bus passively until <paramref name="ct"/> is cancelled.</summary>
    public async Task MonitorAsync(CancellationToken ct)
    {
        int busBytes = bus.BusBytes;
        while (!ct.IsCancellationRequested)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (bus.IsInReset) continue;
            if (bus.PSel.Read() && bus.PEnable.Read() && (bus.PReady?.Read() ?? true))
            {
                bool write = bus.PWrite.Read();
                ulong addr = bus.PAddr.ReadUInt64();
                byte[] d = new byte[busBytes];
                if (write) bus.PWData.ReadBytes(d);
                else bus.PRData.ReadBytes(d);
                ulong strb = write ? (bus.PStrb?.ReadUInt64() ?? ((busBytes >= 64) ? ulong.MaxValue : (1UL << busBytes) - 1UL)) : 0UL;
                byte prot = (byte)(bus.PProt?.ReadUInt64() ?? 0UL);
                bool err = bus.PSlvErr?.Read() ?? false;
                var tx = new ApbObservedTransaction(write, addr, d, strb, prot, err, bus.Clock.CurrentTimePs);
                observed.Add(tx);
                TransactionObserved?.Invoke(tx);
            }
        }
    }
}

/// <summary>Pin bundle for a Wishbone B4 classic master interface.</summary>
public sealed record WishbonePins<WAddr, WData>(
    IProtocolClock Clock,
    IBitPin Cyc, IBitPin Stb, IBitPin We,
    IVectorPin<WAddr> Adr, IVectorPin<WData> DatOut, IVectorPin<WData> DatIn,
    IBitPin Ack, IBitPin? Err = null)
    where WAddr : struct, IWidth
    where WData : struct, IWidth;

/// <summary>Typed Wishbone B4 classic master BFM handling <c>ACK</c>/<c>ERR</c> termination.</summary>
public sealed class WishboneMaster<WAddr, WData>
    where WAddr : struct, IWidth
    where WData : struct, IWidth
{
    readonly WishbonePins<WAddr, WData> pins;

    /// <summary>Create a Wishbone master bound to <paramref name="pins"/>.</summary>
    public WishboneMaster(WishbonePins<WAddr, WData> pins)
    {
        ArgumentNullException.ThrowIfNull(pins);
        this.pins = pins;
    }

    /// <summary>Perform a single Wishbone write cycle; returns true if <c>ERR</c> terminated the transfer.</summary>
    public async Task<bool> WriteAsync(UInt<WAddr> address, UInt<WData> data, CancellationToken cancellation = default)
    {
        pins.Adr.Write(address);
        pins.DatOut.Write(data);
        pins.We.Write(true);
        pins.Cyc.Write(true);
        pins.Stb.Write(true);
        bool err = false;
        while (true)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (pins.Err?.Read() == true) { err = true; break; }
            if (pins.Ack.Read()) break;
        }
        pins.Stb.Write(false);
        pins.Cyc.Write(false);
        pins.We.Write(false);
        return err;
    }

    /// <summary>Perform a single Wishbone read cycle; returns read data and <c>ERR</c> flag.</summary>
    public async Task<(UInt<WData> Data, bool Error)> ReadAsync(UInt<WAddr> address, CancellationToken cancellation = default)
    {
        pins.Adr.Write(address);
        pins.We.Write(false);
        pins.Cyc.Write(true);
        pins.Stb.Write(true);
        UInt<WData> data = new(0);
        bool err = false;
        while (true)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (pins.Err?.Read() == true) { err = true; break; }
            if (pins.Ack.Read()) { data = pins.DatIn.Read(); break; }
        }
        pins.Stb.Write(false);
        pins.Cyc.Write(false);
        return (data, err);
    }
}

/// <summary>Wishbone B3/B4 registered feedback Cycle Type Identifier (<c>CTI</c>).</summary>
public enum WishboneCycleType : byte
{
    /// <summary>Classic Wishbone cycle (0b000).</summary>
    Classic = 0,
    /// <summary>Constant address burst cycle (0b001).</summary>
    ConstantAddressBurst = 1,
    /// <summary>Incrementing address burst cycle (0b010).</summary>
    IncrementingBurst = 2,
    /// <summary>End-of-burst cycle (0b111).</summary>
    EndOfBurst = 7
}

/// <summary>Wishbone B3/B4 Burst Type Extension (<c>BTE</c>).</summary>
public enum WishboneBurstType : byte
{
    /// <summary>Linear incrementing burst (0b00).</summary>
    Linear = 0,
    /// <summary>4-beat wrap burst (0b01).</summary>
    Wrap4 = 1,
    /// <summary>8-beat wrap burst (0b10).</summary>
    Wrap8 = 2,
    /// <summary>16-beat wrap burst (0b11).</summary>
    Wrap16 = 3
}

/// <summary>Arbitrary-width Wishbone B4 classic/pipelined/burst signal bundle with <c>FromPrefix</c> discovery.</summary>
public sealed class WishboneBus
{
    /// <summary>Shared Wishbone clock (<c>clk</c>).</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>Optional reset (<c>rst</c>/<c>rst_n</c>).</summary>
    public IBitPin? Reset { get; init; }
    /// <summary>True when <see cref="Reset"/> is active-high.</summary>
    public bool ResetActiveHigh { get; init; }

    /// <summary>Cycle valid (<c>cyc</c>).</summary>
    public required IBitPin Cyc { get; init; }
    /// <summary>Strobe (<c>stb</c>).</summary>
    public required IBitPin Stb { get; init; }
    /// <summary>Write enable (<c>we</c>).</summary>
    public required IBitPin We { get; init; }
    /// <summary>Address (<c>adr</c>).</summary>
    public required IWideVectorPin Adr { get; init; }
    /// <summary>Master write data (<c>dat_o</c>/<c>dat_wr</c>).</summary>
    public required IWideVectorPin DatOut { get; init; }
    /// <summary>Slave read data (<c>dat_i</c>/<c>dat_rd</c>).</summary>
    public required IWideVectorPin DatIn { get; init; }
    /// <summary>Transfer acknowledge (<c>ack</c>).</summary>
    public required IBitPin Ack { get; init; }
    /// <summary>Optional byte-lane select (<c>sel</c>).</summary>
    public IWideVectorPin? Sel { get; init; }
    /// <summary>Optional pipelined stall (<c>stall</c>).</summary>
    public IBitPin? Stall { get; init; }
    /// <summary>Optional error termination (<c>err</c>).</summary>
    public IBitPin? Err { get; init; }
    /// <summary>Optional retry termination (<c>rty</c>).</summary>
    public IBitPin? Rty { get; init; }
    /// <summary>Optional cycle type identifier (<c>cti</c>).</summary>
    public IWideVectorPin? Cti { get; init; }
    /// <summary>Optional burst type extension (<c>bte</c>).</summary>
    public IWideVectorPin? Bte { get; init; }

    /// <summary>Data bus width in bytes.</summary>
    public int BusBytes => Math.Max(1, DatOut.Width / 8);

    /// <summary>True when <see cref="Reset"/> is asserted.</summary>
    public bool IsInReset => Reset is not null && (Reset.Read() == ResetActiveHigh);

    /// <summary>Auto-wires a <see cref="WishboneBus"/> using <paramref name="resolver"/> and <paramref name="prefix"/>.</summary>
    public static WishboneBus FromPrefix(IPinResolver resolver, IProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(clock);
        IBitPin? rst = reset ?? resolver.OptionalBit(prefix, "rst", "reset", "rst_n", "reset_n");
        return new WishboneBus
        {
            Clock = clock,
            Reset = rst,
            ResetActiveHigh = resetActiveHigh,
            Cyc = resolver.RequireBit(prefix, "cyc", "cyc_o", "cyc_i"),
            Stb = resolver.RequireBit(prefix, "stb", "stb_o", "stb_i"),
            We = resolver.RequireBit(prefix, "we", "we_o", "we_i"),
            Adr = resolver.RequireWide(prefix, "adr", "adr_o", "adr_i"),
            DatOut = resolver.RequireWide(prefix, "dat_o", "dat_wr", "wdata"),
            DatIn = resolver.RequireWide(prefix, "dat_i", "dat_rd", "rdata"),
            Ack = resolver.RequireBit(prefix, "ack", "ack_i", "ack_o"),
            Sel = resolver.OptionalWide(prefix, "sel", "sel_o", "sel_i"),
            Stall = resolver.OptionalBit(prefix, "stall", "stall_i", "stall_o"),
            Err = resolver.OptionalBit(prefix, "err", "err_i", "err_o"),
            Rty = resolver.OptionalBit(prefix, "rty", "rty_i", "rty_o"),
            Cti = resolver.OptionalWide(prefix, "cti", "cti_o", "cti_i"),
            Bte = resolver.OptionalWide(prefix, "bte", "bte_o", "bte_i")
        };
    }

    /// <summary>Auto-wires a <see cref="WishboneBus"/> from a live HDL <see cref="HdlObject"/> scope.</summary>
    public static WishboneBus FromPrefix(HdlObject scope, IProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
        => FromPrefix(new HdlPinResolver(scope), clock, prefix, reset, resetActiveHigh);

    /// <summary>Auto-wires a <see cref="WishboneBus"/> from a <see cref="DirectSimSession"/>.</summary>
    public static WishboneBus FromPrefix(DirectSimSession session, DirectProtocolClock clock, string prefix = "", IBitPin? reset = null, bool resetActiveHigh = false)
        => FromPrefix(new DirectPinResolver(session, clock), clock, prefix, reset, resetActiveHigh);
}

/// <summary>Single Wishbone beat descriptor for classic, pipelined, and burst transfers.</summary>
public readonly record struct WishboneBeat(ulong Address, byte[]? WriteData, ulong Sel, bool IsWrite);

/// <summary>Observed Wishbone cycle recorded by <see cref="WishboneMonitor"/>.</summary>
public sealed record WishboneObservedTransaction(bool IsWrite, ulong Address, byte[] Data, ulong Sel, bool Error, ulong SimTimePs);

/// <summary>Wide Wishbone B4 master supporting classic, pipelined (<c>STALL</c>), and registered feedback burst (<c>CTI</c>/<c>BTE</c>) transfers.</summary>
public sealed class WishbonePipelinedMaster : MemoryInterfaceBase
{
    readonly WishboneBus bus;
    readonly int busBytes;

    /// <summary>Creates a Wishbone pipelined/burst master bound to <paramref name="bus"/>.</summary>
    public WishbonePipelinedMaster(WishboneBus bus, bool pipelined = true)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        Pipelined = pipelined;
        busBytes = bus.BusBytes;
        this.bus.Cyc.Write(false);
        this.bus.Stb.Write(false);
        this.bus.We.Write(false);
    }

    /// <summary>When true, uses Wishbone B4 pipelined <c>STALL</c> framing; when false, uses classic one-beat-at-a-time handshaking.</summary>
    public bool Pipelined { get; set; }

    /// <inheritdoc />
    public override ulong Size => bus.Adr.Width >= 64 ? ulong.MaxValue : (1UL << bus.Adr.Width);

    /// <summary>Executes a pipelined or burst batch of Wishbone operations.</summary>
    public async Task<IReadOnlyList<(byte[] Data, bool Error)>> ExecuteCycleAsync(
        IReadOnlyList<WishboneBeat> ops,
        WishboneBurstType burstType = WishboneBurstType.Linear,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ops);
        if (ops.Count == 0) return [];
        var results = new List<(byte[] Data, bool Error)>(ops.Count);
        bus.Bte?.WriteUInt64((ulong)burstType);

        if (!Pipelined || bus.Stall is null)
        {
            bus.Cyc.Write(true);
            for (int i = 0; i < ops.Count; i++)
            {
                var op = ops[i];
                var cti = ops.Count == 1 ? WishboneCycleType.Classic :
                    (i == ops.Count - 1 ? WishboneCycleType.EndOfBurst : WishboneCycleType.IncrementingBurst);
                bus.Cti?.WriteUInt64((ulong)cti);
                bus.Adr.WriteUInt64(op.Address);
                bus.We.Write(op.IsWrite);
                bus.Sel?.WriteUInt64(op.Sel);
                if (op.IsWrite && op.WriteData is not null) bus.DatOut.WriteBytes(op.WriteData);
                bus.Stb.Write(true);
                while (true)
                {
                    await bus.Clock.RisingEdgeAsync(ct);
                    if (bus.Err?.Read() == true)
                    {
                        results.Add((new byte[busBytes], true));
                        break;
                    }
                    if (bus.Ack.Read())
                    {
                        byte[] rd = new byte[busBytes];
                        if (!op.IsWrite) bus.DatIn.ReadBytes(rd);
                        results.Add((rd, false));
                        break;
                    }
                }
            }
            bus.Stb.Write(false);
            bus.Cyc.Write(false);
            bus.We.Write(false);
            return results;
        }

        // Wishbone B4 pipelined mode with STALL + concurrent ACK counting.
        int issued = 0;
        var inflight = new Queue<WishboneBeat>();
        bus.Cyc.Write(true);
        while (results.Count < ops.Count)
        {
            if (issued < ops.Count)
            {
                var op = ops[issued];
                var cti = ops.Count == 1 ? WishboneCycleType.Classic :
                    (issued == ops.Count - 1 ? WishboneCycleType.EndOfBurst : WishboneCycleType.IncrementingBurst);
                bus.Cti?.WriteUInt64((ulong)cti);
                bus.Adr.WriteUInt64(op.Address);
                bus.We.Write(op.IsWrite);
                bus.Sel?.WriteUInt64(op.Sel);
                if (op.IsWrite && op.WriteData is not null) bus.DatOut.WriteBytes(op.WriteData);
                bus.Stb.Write(true);
            }
            else
            {
                bus.Stb.Write(false);
            }

            await bus.Clock.RisingEdgeAsync(ct);
            if (issued < ops.Count && !bus.Stall.Read())
            {
                inflight.Enqueue(ops[issued]);
                issued++;
            }
            if ((bus.Err?.Read() == true || bus.Ack.Read()) && inflight.Count > 0)
            {
                var done = inflight.Dequeue();
                bool err = bus.Err?.Read() == true;
                byte[] rd = new byte[busBytes];
                if (!done.IsWrite && !err) bus.DatIn.ReadBytes(rd);
                results.Add((rd, err));
            }
        }
        bus.Stb.Write(false);
        bus.Cyc.Write(false);
        bus.We.Write(false);
        return results;
    }

    /// <inheritdoc />
    public override async Task<byte[]> ReadAsync(ulong address, int length, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (length == 0) return [];
        var ops = new List<WishboneBeat>();
        var slices = new List<(int StartLane, int Count)>();
        ulong cur = address;
        int pos = 0;
        ulong fullSel = busBytes >= 64 ? ulong.MaxValue : (1UL << busBytes) - 1UL;
        while (pos < length)
        {
            ulong aligned = (cur / (ulong)busBytes) * (ulong)busBytes;
            int startLane = (int)(cur - aligned);
            int take = Math.Min(length - pos, busBytes - startLane);
            ops.Add(new WishboneBeat(aligned, null, fullSel, false));
            slices.Add((startLane, take));
            pos += take;
            cur += (ulong)take;
        }
        var res = await ExecuteCycleAsync(ops, WishboneBurstType.Linear, ct);
        byte[] dst = new byte[length];
        int dstOff = 0;
        for (int i = 0; i < res.Count; i++)
        {
            if (res[i].Error) throw new InvalidOperationException($"Wishbone ERR during read at 0x{ops[i].Address:X}.");
            res[i].Data.AsSpan(slices[i].StartLane, slices[i].Count).CopyTo(dst.AsSpan(dstOff, slices[i].Count));
            dstOff += slices[i].Count;
        }
        return dst;
    }

    /// <inheritdoc />
    public override async Task WriteAsync(ulong address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        if (data.IsEmpty) return;
        var ops = new List<WishboneBeat>();
        ulong cur = address;
        int pos = 0;
        while (pos < data.Length)
        {
            ulong aligned = (cur / (ulong)busBytes) * (ulong)busBytes;
            int startLane = (int)(cur - aligned);
            byte[] word = new byte[busBytes];
            ulong sel = 0;
            for (int lane = startLane; lane < busBytes && pos < data.Length; lane++)
            {
                word[lane] = data.Span[pos++];
                sel |= 1UL << lane;
                cur++;
            }
            ops.Add(new WishboneBeat(aligned, word, sel, true));
        }
        var res = await ExecuteCycleAsync(ops, WishboneBurstType.Linear, ct);
        for (int i = 0; i < res.Count; i++)
            if (res[i].Error) throw new InvalidOperationException($"Wishbone ERR during write at 0x{ops[i].Address:X}.");
    }
}

/// <summary>Wishbone B4 slave supporting classic, pipelined (<c>STALL</c>), and burst modes over a <see cref="Region"/>.</summary>
public class WishboneSlave
{
    readonly WishboneBus bus;
    readonly int busBytes;

    /// <summary>Backing memory or address-space target.</summary>
    public Region Target { get; set; }

    /// <summary>Pause generator controlling <c>STALL</c> (pipelined) or delayed <c>ACK</c> (classic).</summary>
    public PauseGenerator WaitStates { get; set; } = PauseGenerator.Never;

    /// <summary>Optional error injection callback receiving <c>(address, isWrite)</c>.</summary>
    public Func<ulong, bool, bool>? ErrorInjector { get; set; }

    /// <summary>Creates a Wishbone slave bound to <paramref name="bus"/>.</summary>
    public WishboneSlave(WishboneBus bus, Region? target = null)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        busBytes = bus.BusBytes;
        Target = target ?? new SparseMemoryRegion();
        this.bus.Ack.Write(false);
        this.bus.Err?.Write(false);
        this.bus.Stall?.Write(false);
    }

    /// <summary>Serves Wishbone cycles until <paramref name="ct"/> is cancelled.</summary>
    public async Task ServeAsync(CancellationToken ct)
    {
        ulong cycle = 0;
        while (!ct.IsCancellationRequested)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (bus.IsInReset)
            {
                bus.Ack.Write(false);
                bus.Err?.Write(false);
                bus.Stall?.Write(false);
                continue;
            }

            bool curStall = bus.Stall?.Read() ?? false;
            bool nextStall = WaitStates.ShouldPause(cycle++);
            bus.Stall?.Write(nextStall);
            bool active = bus.Cyc.Read() && bus.Stb.Read();
            bool accept = active && !curStall;

            if (accept)
            {
                ulong addr = (bus.Adr.ReadUInt64() / (ulong)busBytes) * (ulong)busBytes;
                bool we = bus.We.Read();
                bool err = ErrorInjector?.Invoke(addr, we) ?? false;
                if (err)
                {
                    bus.Err?.Write(true);
                    bus.Ack.Write(false);
                }
                else
                {
                    bus.Err?.Write(false);
                    if (we)
                    {
                        byte[] d = new byte[busBytes];
                        bus.DatOut.ReadBytes(d);
                        ulong sel = bus.Sel?.ReadUInt64() ?? ((busBytes >= 64) ? ulong.MaxValue : (1UL << busBytes) - 1UL);
                        for (int lane = 0; lane < busBytes; lane++)
                        {
                            if (((sel >> lane) & 1UL) != 0)
                                await Target.WriteAsync(addr + (ulong)lane, new[] { d[lane] }, ct);
                        }
                    }
                    else
                    {
                        byte[] r = await Target.ReadAsync(addr, busBytes, ct);
                        bus.DatIn.WriteBytes(r);
                    }
                    bus.Ack.Write(true);
                }
            }
            else
            {
                bus.Ack.Write(false);
                bus.Err?.Write(false);
            }
        }
    }
}

/// <summary>Wishbone B4 RAM model wrapping <see cref="WishboneSlave"/> with backdoor read/write and hex dump helpers.</summary>
public class WishboneRam : WishboneSlave
{
    /// <summary>Creates a Wishbone RAM bound to <paramref name="bus"/> and optional shared <paramref name="memory"/>.</summary>
    public WishboneRam(WishboneBus bus, Region? memory = null) : base(bus, memory ?? new SparseMemoryRegion()) { }

    /// <summary>Creates a Wishbone RAM of <paramref name="size"/> bytes.</summary>
    public WishboneRam(WishboneBus bus, ulong size) : base(bus, new SparseMemoryRegion(size)) { }

    /// <summary>Backdoor read into the RAM backing store.</summary>
    public byte[] Read(ulong address, int length) => Target.ReadBytes(address, length);

    /// <summary>Backdoor write into the RAM backing store.</summary>
    public void Write(ulong address, ReadOnlySpan<byte> data) => Target.WriteBytes(address, data);

    /// <summary>Formats a hex dump of the RAM backing store.</summary>
    public string HexDump(ulong address, int length, string prefix = "WB") => Target.HexDump(address, length, prefix);
}

/// <summary>Passive Wishbone B4 monitor capturing completed classic and pipelined cycles.</summary>
public sealed class WishboneMonitor
{
    readonly WishboneBus bus;
    readonly List<WishboneObservedTransaction> observed = [];

    /// <summary>Creates a passive Wishbone monitor on <paramref name="bus"/>.</summary>
    public WishboneMonitor(WishboneBus bus) =>
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));

    /// <summary>Observed completed Wishbone transactions.</summary>
    public IReadOnlyList<WishboneObservedTransaction> ObservedTransactions => observed;

    /// <summary>Event raised on each completed Wishbone transfer.</summary>
    public event Action<WishboneObservedTransaction>? TransactionObserved;

    /// <summary>Monitors the Wishbone bus passively until <paramref name="ct"/> is cancelled.</summary>
    public async Task MonitorAsync(CancellationToken ct)
    {
        int busBytes = bus.BusBytes;
        var reqQueue = new Queue<(bool We, ulong Addr, byte[] WData, ulong Sel)>();
        while (!ct.IsCancellationRequested)
        {
            await bus.Clock.RisingEdgeAsync(ct);
            if (bus.IsInReset) { reqQueue.Clear(); continue; }

            if (bus.Cyc.Read() && bus.Stb.Read() && !(bus.Stall?.Read() ?? false))
            {
                bool we = bus.We.Read();
                ulong addr = bus.Adr.ReadUInt64();
                byte[] wd = new byte[busBytes];
                if (we) bus.DatOut.ReadBytes(wd);
                ulong sel = bus.Sel?.ReadUInt64() ?? ((busBytes >= 64) ? ulong.MaxValue : (1UL << busBytes) - 1UL);
                reqQueue.Enqueue((we, addr, wd, sel));
            }

            if ((bus.Ack.Read() || bus.Err?.Read() == true) && reqQueue.Count > 0)
            {
                var req = reqQueue.Dequeue();
                bool err = bus.Err?.Read() == true;
                byte[] d = req.We ? req.WData : new byte[busBytes];
                if (!req.We && !err) bus.DatIn.ReadBytes(d);
                var tx = new WishboneObservedTransaction(req.We, req.Addr, d, req.Sel, err, bus.Clock.CurrentTimePs);
                observed.Add(tx);
                TransactionObserved?.Invoke(tx);
            }
        }
    }
}

/// <summary>Generic ordered or keyed transaction scoreboard with mismatch diagnostics and drain verification.</summary>
/// <typeparam name="T">Transaction type.</typeparam>
public sealed class ProtocolScoreboard<T>
{
    readonly Queue<T> expected = new();
    readonly IEqualityComparer<T> comparer;

    /// <summary>Total transactions verified as matching.</summary>
    public int Matched { get; private set; }
    /// <summary>Count of expected transactions still awaiting observation.</summary>
    public int Pending => expected.Count;

    /// <summary>Create an ordered transaction scoreboard.</summary>
    public ProtocolScoreboard(IEqualityComparer<T>? comparer = null) =>
        this.comparer = comparer ?? EqualityComparer<T>.Default;

    /// <summary>Enqueue an expected transaction predicted by the reference model.</summary>
    public void Expect(T item) => expected.Enqueue(item);

    /// <summary>Verify an observed DUT transaction against the next expected item.</summary>
    public void Observe(T actual)
    {
        if (expected.Count == 0)
            throw new InvalidOperationException($"Unexpected transaction observed after {Matched} matches: {actual}");
        var want = expected.Dequeue();
        if (!comparer.Equals(want, actual))
            throw new InvalidOperationException($"Scoreboard mismatch at transaction #{Matched}: expected {want}, observed {actual}");
        Matched++;
    }

    /// <summary>Assert that all expected transactions were observed with none remaining pending.</summary>
    public void AssertDrained()
    {
        if (expected.Count > 0)
            throw new InvalidOperationException($"Scoreboard has {expected.Count} unobserved expected transaction(s) (next: {expected.Peek()}).");
    }
}
