using System.Numerics;
using System.Runtime.InteropServices;
using SharpTestBench;
using SharpTestBench.Protocols;

public static class Entry
{
    [UnmanagedCallersOnly]
    public static int Initialize(nint p, int n) => Regression.Initialize(typeof(Entry).Assembly);

    static void AssertTrue(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static void AssertBytesEqual(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual, string context)
    {
        if (!expected.SequenceEqual(actual))
            throw new Exception($"{context}: expected [{Convert.ToHexString(expected)}], got [{Convert.ToHexString(actual)}].");
    }

    [SimTest]
    public static async Task AxiLiteRtl_DrivesAxiMemory(TestContext ctx)
    {
        var clk = ctx.Dut.Child("clk").Signal<W1>();
        var rstN = ctx.Dut.Child("reset_n").Signal<W1>();
        new SignalWidePin(ctx.Dut.Child("stall_aw").Signal()).WriteBigInt(BigInteger.Zero);
        new SignalWidePin(ctx.Dut.Child("stall_w").Signal()).WriteBigInt(BigInteger.Zero);
        new SignalWidePin(ctx.Dut.Child("stall_ar").Signal()).WriteBigInt(BigInteger.Zero);
        new SignalWidePin(ctx.Dut.Child("fault").Signal()).WriteBigInt(BigInteger.Zero);
        rstN.Write(new UInt<W1>(0));

        _ = ctx.StartSoon(new SimClock(clk, 10, 5, ClockImplementation.Managed).Run);
        var clock = new SignalProtocolClock(clk, ctx.Runtime);

        for (int i = 0; i < 4; i++) await clock.RisingEdgeAsync();
        rstN.Write(new UInt<W1>(1));
        await clock.RisingEdgeAsync();

        var bus = AxiLiteBus.FromPrefix(ctx.Dut, clock, "", reset: new SignalBitPin(rstN), resetActiveHigh: false);
        var monitor = new AxiLiteMonitor(bus);
        using var monCts = new CancellationTokenSource();
        var monTask = monitor.MonitorAsync(monCts.Token);
        using var master = new AxiLitePipelinedMaster(bus);

        byte[] initial = [0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88];
        var wFull = await master.InitWrite(0x10, initial);
        AssertTrue(wFull.Response == AxiResponse.Okay, $"Full write expected OKAY, got {wFull.Response}.");

        // Sub-word narrow strobe write updating bytes 0x11..0x12 inside aligned word 0x10
        var wSub = await master.InitWrite(0x11, new byte[] { 0xAA, 0xBB });
        AssertTrue(wSub.Response == AxiResponse.Okay, $"Narrow strobe write expected OKAY, got {wSub.Response}.");

        var rd = await master.InitRead(0x10, 8);
        AssertTrue(rd.Response == AxiResponse.Okay, $"Read expected OKAY, got {rd.Response}.");
        AssertBytesEqual([0x11, 0xAA, 0xBB, 0x44, 0x55, 0x66, 0x77, 0x88], rd.Data, "AXI-Lite RTL readback");

        // Illegal address (>= 256) triggers SLVERR on both write and read
        var errW = await master.InitWrite(0x100, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF });
        AssertTrue(errW.Response == AxiResponse.SlvErr, $"Expected SLVERR on illegal write, got {errW.Response}.");
        var errR = await master.InitRead(0x100, 4);
        AssertTrue(errR.Response == AxiResponse.SlvErr, $"Expected SLVERR on illegal read, got {errR.Response}.");

        await clock.RisingEdgeAsync();
        AssertTrue(monitor.ObservedTransactions.Count >= 6, $"Expected >= 6 observed transactions, saw {monitor.ObservedTransactions.Count}.");
        AssertTrue(monitor.Checker.Violations.Count == 0, $"Unexpected AXI4-Lite protocol checker violations: {monitor.Checker.Violations.Count}.");

        monCts.Cancel();
        try { await monTask; } catch (OperationCanceledException) { }
    }

    [SimTest]
    public static async Task AxisRtl_DrivesForencichAxisRegister(TestContext ctx)
    {
        var clk = ctx.Dut.Child("clk").Signal<W1>();
        var rst = ctx.Dut.Child("rst").Signal<W1>();
        new SignalWidePin(ctx.Dut.Child("fault").Signal()).WriteBigInt(BigInteger.Zero);
        rst.Write(new UInt<W1>(1));

        _ = ctx.StartSoon(new SimClock(clk, 10, 5, ClockImplementation.Managed).Run);
        var clock = new SignalProtocolClock(clk, ctx.Runtime);

        for (int i = 0; i < 4; i++) await clock.RisingEdgeAsync();
        rst.Write(new UInt<W1>(0));
        await clock.RisingEdgeAsync();

        var rstPin = new SignalBitPin(rst);
        var sBus = AxiStreamBus.FromPrefix(ctx.Dut, clock, "s_axis", reset: rstPin, resetActiveHigh: true);
        var mBus = AxiStreamBus.FromPrefix(ctx.Dut, clock, "m_axis", reset: rstPin, resetActiveHigh: true);

        using var source = new AxiStreamSource(sBus);
        using var sink = new AxiStreamSink(mBus) { Pause = PauseGenerator.Periodic(2, 1) };
        var monitor = new AxiStreamMonitor(mBus);
        using var monCts = new CancellationTokenSource();
        var monTask = monitor.MonitorAsync(monCts.Token);
        sink.Start();

        var f1 = new AxiStreamFrame(new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55 }, id: new BigInteger(5), dest: new BigInteger(9), user: new BigInteger(2));
        var f2 = new AxiStreamFrame(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD }, id: new BigInteger(2), dest: new BigInteger(3), user: new BigInteger(1));
        await source.SendAsync(f1);
        await source.SendAsync(f2);

        var r1 = await sink.RecvAsync(compact: true);
        var r2 = await sink.RecvAsync(compact: true);

        AssertBytesEqual(f1.Data, r1.Data, "AXIS frame 1 data");
        AssertTrue(r1.Id is { Length: > 0 } && r1.Id[0] == new BigInteger(5), "AXIS frame 1 TID mismatch.");
        AssertTrue(r1.Dest is { Length: > 0 } && r1.Dest[0] == new BigInteger(9), "AXIS frame 1 TDEST mismatch.");
        AssertTrue(r1.User is { Length: > 0 } && r1.User[0] == new BigInteger(2), "AXIS frame 1 TUSER mismatch.");

        AssertBytesEqual(f2.Data, r2.Data, "AXIS frame 2 data");
        AssertTrue(r2.Id is { Length: > 0 } && r2.Id[0] == new BigInteger(2), "AXIS frame 2 TID mismatch.");
        AssertTrue(r2.Dest is { Length: > 0 } && r2.Dest[0] == new BigInteger(3), "AXIS frame 2 TDEST mismatch.");
        AssertTrue(r2.User is { Length: > 0 } && r2.User[0] == new BigInteger(1), "AXIS frame 2 TUSER mismatch.");

        await clock.RisingEdgeAsync();
        AssertTrue(monitor.ObservedFrames.Count >= 2, $"Expected >= 2 monitored AXIS frames, saw {monitor.ObservedFrames.Count}.");

        monCts.Cancel();
        try { await monTask; } catch (OperationCanceledException) { }
    }

    [SimTest]
    public static async Task ApbRtl_DrivesApbRegBank(TestContext ctx)
    {
        var clk = ctx.Dut.Child("clk").Signal<W1>();
        var presetn = ctx.Dut.Child("presetn").Signal<W1>();
        presetn.Write(new UInt<W1>(0));

        _ = ctx.StartSoon(new SimClock(clk, 10, 5, ClockImplementation.Managed).Run);
        var clock = new SignalProtocolClock(clk, ctx.Runtime);

        for (int i = 0; i < 4; i++) await clock.RisingEdgeAsync();
        presetn.Write(new UInt<W1>(1));
        await clock.RisingEdgeAsync();

        var bus = ApbBus.FromPrefix(ctx.Dut, clock, "", reset: new SignalBitPin(presetn), resetActiveHigh: false);
        var monitor = new ApbMonitor(bus);
        using var monCts = new CancellationTokenSource();
        var monTask = monitor.MonitorAsync(monCts.Token);
        var master = new ApbWideMaster(bus);

        bool errW0 = await master.WriteWordTransferAsync(0x04, new byte[] { 0x44, 0x33, 0x22, 0x11 }, strobe: 0xF);
        AssertTrue(!errW0, "APB full write expected OKAY.");

        bool errW1 = await master.WriteWordTransferAsync(0x04, new byte[] { 0x00, 0xAA, 0x00, 0x00 }, strobe: 0x2);
        AssertTrue(!errW1, "APB narrow strobe write expected OKAY.");

        var (rd, errR0) = await master.ReadWordTransferAsync(0x04);
        AssertTrue(!errR0, "APB readback expected OKAY.");
        AssertBytesEqual([0x44, 0xAA, 0x22, 0x11], rd, "APB RTL readback");

        bool errBadW = await master.WriteWordTransferAsync(0x40, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, strobe: 0xF);
        AssertTrue(errBadW, "APB out-of-range write expected PSLVERR.");
        var (_, errBadR) = await master.ReadWordTransferAsync(0x40);
        AssertTrue(errBadR, "APB out-of-range read expected PSLVERR.");

        await clock.RisingEdgeAsync();
        AssertTrue(monitor.ObservedTransactions.Count >= 5, $"Expected >= 5 APB transfers, saw {monitor.ObservedTransactions.Count}.");

        monCts.Cancel();
        try { await monTask; } catch (OperationCanceledException) { }
    }

    [SimTest]
    public static async Task WishboneRtl_DrivesWbSram(TestContext ctx)
    {
        var clk = ctx.Dut.Child("clk").Signal<W1>();
        var rst = ctx.Dut.Child("rst").Signal<W1>();
        rst.Write(new UInt<W1>(1));

        _ = ctx.StartSoon(new SimClock(clk, 10, 5, ClockImplementation.Managed).Run);
        var clock = new SignalProtocolClock(clk, ctx.Runtime);

        for (int i = 0; i < 4; i++) await clock.RisingEdgeAsync();
        rst.Write(new UInt<W1>(0));
        await clock.RisingEdgeAsync();

        var bus = WishboneBus.FromPrefix(ctx.Dut, clock, "", reset: new SignalBitPin(rst), resetActiveHigh: true);
        var monitor = new WishboneMonitor(bus);
        using var monCts = new CancellationTokenSource();
        var monTask = monitor.MonitorAsync(monCts.Token);
        var master = new WishbonePipelinedMaster(bus, pipelined: true);

        var wOps = new[]
        {
            new WishboneBeat(0x00, [0x11, 0x22, 0x33, 0x44], 0xF, true),
            new WishboneBeat(0x04, [0x55, 0x66, 0x77, 0x88], 0xF, true),
            new WishboneBeat(0x08, [0x99, 0xAA, 0xBB, 0xCC], 0xF, true),
            new WishboneBeat(0x04, [0x00, 0x00, 0xEE, 0x00], 0x4, true),
        };
        var wRes = await master.ExecuteCycleAsync(wOps);
        AssertTrue(wRes.Count == 4 && wRes.All(r => !r.Error), "Wishbone pipelined writes expected 4x ACK.");

        var rOps = new[]
        {
            new WishboneBeat(0x00, null, 0xF, false),
            new WishboneBeat(0x04, null, 0xF, false),
            new WishboneBeat(0x08, null, 0xF, false),
            new WishboneBeat(0x40, null, 0xF, false),
        };
        var rRes = await master.ExecuteCycleAsync(rOps);
        AssertTrue(rRes.Count == 4, "Wishbone pipelined reads count mismatch.");
        AssertBytesEqual([0x11, 0x22, 0x33, 0x44], rRes[0].Data, "WB addr 0x00");
        AssertBytesEqual([0x55, 0x66, 0xEE, 0x88], rRes[1].Data, "WB addr 0x04 masked");
        AssertBytesEqual([0x99, 0xAA, 0xBB, 0xCC], rRes[2].Data, "WB addr 0x08");
        AssertTrue(rRes[3].Error, "Wishbone out-of-range read expected ERR.");

        await clock.RisingEdgeAsync();
        AssertTrue(monitor.ObservedTransactions.Count >= 8, $"Expected >= 8 WB cycles, saw {monitor.ObservedTransactions.Count}.");

        monCts.Cancel();
        try { await monTask; } catch (OperationCanceledException) { }
    }

    [SimTest]
    public static async Task SpiRtl_DrivesSpiEcho(TestContext ctx)
    {
        var clk = ctx.Dut.Child("clk").Signal<W1>();
        var rstN = ctx.Dut.Child("rst_n").Signal<W1>();
        rstN.Write(new UInt<W1>(0));

        var bus = new SpiBus
        {
            Clock = new SignalProtocolClock(clk, ctx.Runtime),
            Sclk = new SignalBitPin(ctx.Dut.Child("sclk").Signal<W1>()),
            CsN = new SignalBitPin(ctx.Dut.Child("cs_n").Signal<W1>()),
            Mosi = new SignalBitPin(ctx.Dut.Child("mosi").Signal<W1>()),
            Miso = new SignalBitPin(ctx.Dut.Child("miso").Signal<W1>())
        };
        var master = new SpiMaster(bus, SpiMode.Mode0, lsbFirst: false);

        _ = ctx.StartSoon(new SimClock(clk, 10, 5, ClockImplementation.Managed).Run);
        for (int i = 0; i < 4; i++) await bus.Clock.RisingEdgeAsync();
        rstN.Write(new UInt<W1>(1));
        await bus.Clock.RisingEdgeAsync();

        byte[] tx = [0x12, 0xAB, 0x34];
        byte[] rx = await master.TransferAsync(tx);
        AssertBytesEqual([0xA5, 0x12 ^ 0x5A, 0xAB ^ 0x5A], rx, "SPI Mode 0 echo frame");
    }

    [SimTest]
    public static async Task UartRtl_DrivesUartEcho(TestContext ctx)
    {
        var clk = ctx.Dut.Child("clk").Signal<W1>();
        var rstN = ctx.Dut.Child("rst_n").Signal<W1>();
        var dutRx = new SignalBitPin(ctx.Dut.Child("rx").Signal<W1>());
        var dutTx = new SignalBitPin(ctx.Dut.Child("tx").Signal<W1>());
        rstN.Write(new UInt<W1>(0));

        var clock = new SignalProtocolClock(clk, ctx.Runtime);
        var uart = new UartTransceiver(clock, tx: dutRx, rx: dutTx, ticksPerBit: 4);

        _ = ctx.StartSoon(new SimClock(clk, 10, 5, ClockImplementation.Managed).Run);
        for (int i = 0; i < 4; i++) await clock.RisingEdgeAsync();
        rstN.Write(new UInt<W1>(1));
        await clock.RisingEdgeAsync();

        foreach (byte expected in new byte[] { 0x53, 0xA9 })
        {
            var rxTask = uart.ReceiveByteAsync();
            await uart.SendByteAsync(expected);
            byte actual = await rxTask;
            AssertTrue(actual == expected, $"UART echo mismatch: expected 0x{expected:X2}, got 0x{actual:X2}.");
        }
    }

    [SimTest]
    public static async Task JtagRtl_DrivesJtagTap(TestContext ctx)
    {
        var clk = ctx.Dut.Child("clk").Signal<W1>();
        var trstN = ctx.Dut.Child("trst_n").Signal<W1>();
        trstN.Write(new UInt<W1>(0));

        var clock = new SignalProtocolClock(clk, ctx.Runtime);
        var bus = new JtagBus
        {
            Clock = clock,
            Tck = new SignalBitPin(ctx.Dut.Child("tck").Signal<W1>()),
            Tms = new SignalBitPin(ctx.Dut.Child("tms").Signal<W1>()),
            Tdi = new SignalBitPin(ctx.Dut.Child("tdi").Signal<W1>()),
            Tdo = new SignalBitPin(ctx.Dut.Child("tdo").Signal<W1>()),
            TrstN = new SignalBitPin(trstN)
        };
        var master = new JtagMaster(bus);

        _ = ctx.StartSoon(new SimClock(clk, 10, 5, ClockImplementation.Managed).Run);
        for (int i = 0; i < 4; i++) await clock.RisingEdgeAsync();
        trstN.Write(new UInt<W1>(1));
        await clock.RisingEdgeAsync();

        uint idcode = await master.ReadIdcodeAsync(idcodeOpcode: 1, irLength: 4);
        AssertTrue(idcode == 0x13579BDFU, $"JTAG IDCODE mismatch: got 0x{idcode:X8}.");

        await master.ShiftIrAsync(2, 4);
        BigInteger firstDr = await master.ShiftDrAsync(new BigInteger(0xBEEF), 16);
        AssertTrue(firstDr == new BigInteger(0xCAFE), $"JTAG initial user_dr mismatch: got 0x{firstDr:X}.");

        BigInteger updatedDr = await master.ShiftDrAsync(BigInteger.Zero, 16);
        AssertTrue(updatedDr == new BigInteger(0xBEEF), $"JTAG updated user_dr mismatch: got 0x{updatedDr:X}.");
    }

    [SimTest]
    public static async Task TileLinkUlRtl_DrivesTlUlMem(TestContext ctx)
    {
        var clk = ctx.Dut.Child("clk").Signal<W1>();
        var rst = ctx.Dut.Child("rst").Signal<W1>();
        rst.Write(new UInt<W1>(1));

        _ = ctx.StartSoon(new SimClock(clk, 10, 5, ClockImplementation.Managed).Run);
        var clock = new SignalProtocolClock(clk, ctx.Runtime);
        for (int i = 0; i < 4; i++) await clock.RisingEdgeAsync();
        rst.Write(new UInt<W1>(0));
        await clock.RisingEdgeAsync();

        var bus = TileLinkUHBus.FromPrefix(new HdlPinResolver(ctx.Dut), clock, "", reset: new SignalBitPin(rst), resetActiveHigh: true);
        var master = new TileLinkUHMaster(bus, addressSpaceSize: 256) { SourceId = 5 };

        await master.WriteAsync(0x08, new byte[] { 0x10, 0x20, 0x30, 0x40, 0x50, 0x60, 0x70, 0x80 });
        await master.WriteAsync(0x09, new byte[] { 0xFF, 0xEE });
        byte[] rb = await master.ReadAsync(0x08, 8);
        AssertBytesEqual([0x10, 0xFF, 0xEE, 0x40, 0x50, 0x60, 0x70, 0x80], rb, "TileLink-UL readback");

        bool denied = false;
        try { _ = await master.ReadAsync(0x40, 4); }
        catch (IOException) { denied = true; }
        AssertTrue(denied, "Expected TileLink Get at out-of-range address 0x40 to be denied.");
    }

    [SimTest]
    public static async Task Axi4FullRtl_DrivesAxi4BurstSram(TestContext ctx)
    {
        var clk = ctx.Dut.Child("clk").Signal<W1>();
        var rstN = ctx.Dut.Child("reset_n").Signal<W1>();
        rstN.Write(new UInt<W1>(0));

        _ = ctx.StartSoon(new SimClock(clk, 10, 5, ClockImplementation.Managed).Run);
        var clock = new SignalProtocolClock(clk, ctx.Runtime);
        for (int i = 0; i < 4; i++) await clock.RisingEdgeAsync();
        rstN.Write(new UInt<W1>(1));
        await clock.RisingEdgeAsync();

        var bus = new Axi4Bus<W4, W12, W32, W4>
        {
            Clock = clock,
            AwId = new SignalVectorPin<W4>(ctx.Dut.Child("awid").Signal<W4>()),
            AwAddr = new SignalVectorPin<W12>(ctx.Dut.Child("awaddr").Signal<W12>()),
            AwLen = new SignalVectorPin<W8>(ctx.Dut.Child("awlen").Signal<W8>()),
            AwSize = new SignalVectorPin<Axi4SizeWidth>(ctx.Dut.Child("awsize").Signal<Axi4SizeWidth>()),
            AwBurst = new SignalVectorPin<Axi4BurstWidth>(ctx.Dut.Child("awburst").Signal<Axi4BurstWidth>()),
            AwValid = new SignalBitPin(ctx.Dut.Child("awvalid").Signal<W1>()),
            AwReady = new SignalBitPin(ctx.Dut.Child("awready").Signal<W1>()),
            WData = new SignalVectorPin<W32>(ctx.Dut.Child("wdata").Signal<W32>()),
            WStrb = new SignalVectorPin<W4>(ctx.Dut.Child("wstrb").Signal<W4>()),
            WLast = new SignalBitPin(ctx.Dut.Child("wlast").Signal<W1>()),
            WValid = new SignalBitPin(ctx.Dut.Child("wvalid").Signal<W1>()),
            WReady = new SignalBitPin(ctx.Dut.Child("wready").Signal<W1>()),
            BId = new SignalVectorPin<W4>(ctx.Dut.Child("bid").Signal<W4>()),
            BResp = new SignalVectorPin<AxiRespWidth>(ctx.Dut.Child("bresp").Signal<AxiRespWidth>()),
            BValid = new SignalBitPin(ctx.Dut.Child("bvalid").Signal<W1>()),
            BReady = new SignalBitPin(ctx.Dut.Child("bready").Signal<W1>()),
            ArId = new SignalVectorPin<W4>(ctx.Dut.Child("arid").Signal<W4>()),
            ArAddr = new SignalVectorPin<W12>(ctx.Dut.Child("araddr").Signal<W12>()),
            ArLen = new SignalVectorPin<W8>(ctx.Dut.Child("arlen").Signal<W8>()),
            ArSize = new SignalVectorPin<Axi4SizeWidth>(ctx.Dut.Child("arsize").Signal<Axi4SizeWidth>()),
            ArBurst = new SignalVectorPin<Axi4BurstWidth>(ctx.Dut.Child("arburst").Signal<Axi4BurstWidth>()),
            ArValid = new SignalBitPin(ctx.Dut.Child("arvalid").Signal<W1>()),
            ArReady = new SignalBitPin(ctx.Dut.Child("arready").Signal<W1>()),
            RId = new SignalVectorPin<W4>(ctx.Dut.Child("rid").Signal<W4>()),
            RData = new SignalVectorPin<W32>(ctx.Dut.Child("rdata").Signal<W32>()),
            RResp = new SignalVectorPin<AxiRespWidth>(ctx.Dut.Child("rresp").Signal<AxiRespWidth>()),
            RLast = new SignalBitPin(ctx.Dut.Child("rlast").Signal<W1>()),
            RValid = new SignalBitPin(ctx.Dut.Child("rvalid").Signal<W1>()),
            RReady = new SignalBitPin(ctx.Dut.Child("rready").Signal<W1>()),
        };

        var checker = new Axi4ProtocolChecker();
        var master = new Axi4Master<W4, W12, W32, W4>(bus, checker);

        // 1. INCR 4-beat burst
        var wIncr = await master.WriteBurstAsync(new Axi4WriteRequest(
            Address: 0x20,
            Beats: [0x11111111UL, 0x22222222UL, 0x33333333UL, 0x44444444UL],
            Id: 3, Burst: Axi4BurstType.Incr, SizeLog2: 2));
        AssertTrue(wIncr.Id == 3 && wIncr.Response == AxiResponse.Okay, "AXI4 INCR write response mismatch.");

        var rIncr = await master.ReadBurstAsync(new Axi4ReadRequest(Id: 7, Address: 0x20, BeatCount: 4, SizeLog2: 2, Burst: Axi4BurstType.Incr));
        AssertTrue(rIncr.Id == 7 && rIncr.Beats.Count == 4, "AXI4 INCR read metadata mismatch.");
        AssertTrue(rIncr.Beats.SequenceEqual([0x11111111UL, 0x22222222UL, 0x33333333UL, 0x44444444UL]), "AXI4 INCR read data mismatch.");

        // 2. WRAP 4-beat burst starting at 0x48 inside [0x40..0x4F]
        var wWrap = await master.WriteBurstAsync(new Axi4WriteRequest(
            Address: 0x48,
            Beats: [0xA0A0A0A0UL, 0xB1B1B1B1UL, 0xC2C2C2C2UL, 0xD3D3D3D3UL],
            Id: 5, Burst: Axi4BurstType.Wrap, SizeLog2: 2));
        AssertTrue(wWrap.Id == 5 && wWrap.Response == AxiResponse.Okay, "AXI4 WRAP write response mismatch.");

        var rWrap = await master.ReadBurstAsync(new Axi4ReadRequest(Id: 6, Address: 0x40, BeatCount: 4, SizeLog2: 2, Burst: Axi4BurstType.Incr));
        AssertTrue(rWrap.Beats.SequenceEqual([0xC2C2C2C2UL, 0xD3D3D3D3UL, 0xA0A0A0A0UL, 0xB1B1B1B1UL]), "AXI4 WRAP layout mismatch.");

        // 3. Narrow byte-strobe overwrite + FIXED 2-beat burst
        var wNarrow = await master.WriteBurstAsync(new Axi4WriteRequest(
            Address: 0x24,
            Beats: [0x00EEFF00UL],
            Strobes: [0b0110UL],
            Id: 2, Burst: Axi4BurstType.Incr, SizeLog2: 2));
        AssertTrue(wNarrow.Response == AxiResponse.Okay, "AXI4 narrow strobe write failed.");
        var rNarrow = await master.ReadBurstAsync(new Axi4ReadRequest(Id: 2, Address: 0x24, BeatCount: 1, SizeLog2: 2, Burst: Axi4BurstType.Incr));
        AssertTrue(rNarrow.Beats[0] == 0x22EEFF22UL, $"AXI4 narrow strobe mismatch: got 0x{rNarrow.Beats[0]:X8}.");

        var wFixed = await master.WriteBurstAsync(new Axi4WriteRequest(
            Address: 0x10,
            Beats: [0x12345678UL, 0xCAFEBABEUL],
            Id: 9, Burst: Axi4BurstType.Fixed, SizeLog2: 2));
        AssertTrue(wFixed.Id == 9 && wFixed.Response == AxiResponse.Okay, "AXI4 FIXED write failed.");
        var rFixed = await master.ReadBurstAsync(new Axi4ReadRequest(Id: 9, Address: 0x10, BeatCount: 1, SizeLog2: 2, Burst: Axi4BurstType.Fixed));
        AssertTrue(rFixed.Beats[0] == 0xCAFEBABEUL, $"AXI4 FIXED final beat mismatch: got 0x{rFixed.Beats[0]:X8}.");

        AssertTrue(checker.Violations.Count == 0, $"AXI4 protocol checker violations: {checker.Violations.Count}.");
    }

    readonly struct W12 : IWidth
    {
        public static int Bits => 12;
    }
}
