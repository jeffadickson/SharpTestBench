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
}
