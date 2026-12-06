using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using SharpTestBench.Protocols;
using Xunit;

namespace SharpTestBench.Tests;

public sealed class ProtocolAxiParityTests
{
    [Fact]
    public async Task AddressSpace_Regions_Windows_And_MemoryPool_Work()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var space = new AddressSpace(0x10_0000);
        var ram = new MemoryRegion(4096);
        var sparse = new SparseMemoryRegion(0x4000);

        uint reg0 = 0x1234_5678;
        var periph = new PeripheralRegion(256,
            (addr, len, _) =>
            {
                byte[] buf = new byte[len];
                if (addr == 0 && len == 4) BinaryPrimitives.WriteUInt32LittleEndian(buf, reg0);
                return Task.FromResult(buf);
            },
            (addr, src, _) =>
            {
                if (addr == 0 && src.Length == 4) reg0 = BinaryPrimitives.ReadUInt32LittleEndian(src.Span);
                return Task.CompletedTask;
            });

        space.RegisterRegion(ram, 0x0000, 4096);
        space.RegisterRegion(sparse, 0x2000, 0x4000, offset: 0x100);
        space.RegisterRegion(periph, 0x8000, 256);

        await space.WriteQwordAsync(0x0010, 0x0102_0304_0506_0708UL, bigEndian: true, ct);
        Assert.Equal(0x0102_0304_0506_0708UL, await space.ReadQwordAsync(0x0010, bigEndian: true, ct));

        await space.WriteDwordAsync(0x2040, 0xCAFE_BABEU, ct: ct);
        Assert.Equal(0xCAFE_BABEU, await sparse.ReadDwordAsync(0x140, ct: ct));

        Assert.Equal(0x1234_5678U, await space.ReadDwordAsync(0x8000, ct: ct));
        await space.WriteDwordAsync(0x8000, 0xDEAD_BEEFU, ct: ct);
        Assert.Equal(0xDEAD_BEEFU, reg0);

        var win = new MemoryWindow(ram, 0x100, 512);
        win.WriteBytes(0x10, [10, 20, 30]);
        Assert.Equal([10, 20, 30], await ram.ReadAsync(0x110, 3, ct));

        var pool = new MemoryPool(ram, 0x200, 0x400);
        var alloc1 = pool.AllocWindow(128);
        var alloc2 = pool.AllocWindow(256);
        Assert.Equal(0UL, alloc1.BaseAddress & 127UL);
        Assert.Equal(0UL, alloc2.BaseAddress & 255UL);
        pool.Free(alloc1);
        pool.Free(alloc2);

        string dump = ram.HexDump(0x0010, 16, "MEM");
        Assert.Contains("MEM", dump);
        Assert.Contains("00000010:", dump);
    }

    static AxiWideBus CreateVirtualAxiBus(VirtualProtocolClock clock, int dataBits, int addrBits = 32, bool withAxi3Wid = false)
    {
        int strbBits = Math.Max(1, dataBits / 8);
        return new AxiWideBus
        {
            Clock = clock,
            AwId = new VirtualWidePin(4, clock),
            AwAddr = new VirtualWidePin(addrBits, clock),
            AwLen = new VirtualWidePin(8, clock),
            AwSize = new VirtualWidePin(3, clock),
            AwBurst = new VirtualWidePin(2, clock),
            AwValid = new VirtualBitPin(clock),
            AwReady = new VirtualBitPin(clock),
            WId = withAxi3Wid ? new VirtualWidePin(4, clock) : null,
            WData = new VirtualWidePin(dataBits, clock),
            WStrb = new VirtualWidePin(strbBits, clock),
            WLast = new VirtualBitPin(clock),
            WValid = new VirtualBitPin(clock),
            WReady = new VirtualBitPin(clock),
            BId = new VirtualWidePin(4, clock),
            BResp = new VirtualWidePin(2, clock),
            BValid = new VirtualBitPin(clock),
            BReady = new VirtualBitPin(clock),
            ArId = new VirtualWidePin(4, clock),
            ArAddr = new VirtualWidePin(addrBits, clock),
            ArLen = new VirtualWidePin(8, clock),
            ArSize = new VirtualWidePin(3, clock),
            ArBurst = new VirtualWidePin(2, clock),
            ArValid = new VirtualBitPin(clock),
            ArReady = new VirtualBitPin(clock),
            RId = new VirtualWidePin(4, clock),
            RData = new VirtualWidePin(dataBits, clock),
            RResp = new VirtualWidePin(2, clock),
            RLast = new VirtualBitPin(clock),
            RValid = new VirtualBitPin(clock),
            RReady = new VirtualBitPin(clock)
        };
    }

    [Theory]
    [InlineData(128)]
    [InlineData(256)]
    public async Task AxiFullMasterAndRam_WidePipelined4KbSplitAndMultiId_Works(int dataBits)
    {
        var clock = new VirtualProtocolClock(4_000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var bus = CreateVirtualAxiBus(clock, dataBits);
        var checker = new Axi4ProtocolChecker();
        var shared = new SparseMemoryRegion(0x2_0000);
        var ram = new AxiRam(bus, shared, checker);
        ram.WriteIf.AwPause = PauseGenerator.Periodic(3, 1);
        ram.WriteIf.WPause = PauseGenerator.Periodic(4, 1);
        ram.ReadIf.ArPause = PauseGenerator.Periodic(2, 1);
        ram.ReadIf.RPause = PauseGenerator.Periodic(5, 1);

        var monitor = new AxiMonitor(bus, checker);
        using var master = new AxiFullMaster(bus, AxiProtocolVersion.Axi4, checker);

        Task ramTask = ram.ServeAsync(cts.Token);
        Task monTask = monitor.MonitorAsync(cts.Token);

        // 1. Write & read crossing a 4KB boundary (0xF80 .. 0x1100 -> 384 bytes)
        byte[] cross4Kb = Enumerable.Range(0, 384).Select(i => (byte)(i * 7 + 3)).ToArray();
        var wRes = await VirtualClockPump.RunAsync(clock, master.InitWrite(0x0F80, cross4Kb, new AxiBurstOptions(Id: 2), cts.Token));
        Assert.Equal(AxiResponse.Okay, wRes.Response);

        var rRes = await VirtualClockPump.RunAsync(clock, master.InitRead(0x0F80, cross4Kb.Length, new AxiBurstOptions(Id: 5), cts.Token));
        Assert.Equal(cross4Kb, rRes.Data);
        Assert.All(rRes.Responses, r => Assert.Equal(AxiResponse.Okay, r));

        // 2. Concurrent outstanding multi-ID operations
        var w1 = master.InitWrite(0x4003, Encoding.ASCII.GetBytes("Unaligned-MultiID-One!"), new AxiBurstOptions(Id: 1), cts.Token);
        var w2 = master.InitWrite(0x5010, new byte[] { 11, 22, 33, 44, 55, 66, 77, 88 }, new AxiBurstOptions(Id: 3), cts.Token);
        await VirtualClockPump.RunAsync(clock, Task.WhenAll(w1, w2));

        var r1 = master.InitRead(0x4003, 22, new AxiBurstOptions(Id: 1), cts.Token);
        var r2 = master.InitRead(0x5010, 8, new AxiBurstOptions(Id: 3), cts.Token);
        await VirtualClockPump.RunAsync(clock, Task.WhenAll(r1, r2));
        Assert.Equal("Unaligned-MultiID-One!"u8.ToArray(), (await r1).Data);
        Assert.Equal([11, 22, 33, 44, 55, 66, 77, 88], (await r2).Data);

        Assert.True(monitor.ObservedTransactions.Count >= 6);
        Assert.Empty(checker.Violations);

        cts.Cancel();
        try { await Task.WhenAll(ramTask, monTask); } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task Axi3_16BeatSplit_WBeforeAw_And_SlvErrInjection_Works()
    {
        var clock = new VirtualProtocolClock(4_000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var bus = CreateVirtualAxiBus(clock, dataBits: 64, withAxi3Wid: true);
        var ram = new AxiRam(bus, 0x1_0000);
        ram.WriteIf.ErrorInjector = (addr, _) => addr >= 0x8000 ? AxiResponse.SlvErr : AxiResponse.Okay;
        ram.ReadIf.ErrorInjector = (addr, _) => addr >= 0x8000 ? AxiResponse.SlvErr : AxiResponse.Okay;

        using var master = new AxiFullMaster(bus, AxiProtocolVersion.Axi3);
        master.WriteIf.AwPause = PauseGenerator.FromSequence([true, true, true, false], repeat: false);

        Task ramTask = ram.ServeAsync(cts.Token);

        byte[] big = Enumerable.Range(0, 160).Select(i => (byte)i).ToArray();
        var wr = await VirtualClockPump.RunAsync(clock, master.InitWrite(0x2000, big, new AxiBurstOptions(Id: 7), cts.Token));
        Assert.Equal(AxiResponse.Okay, wr.Response);
        Assert.Equal(big, await VirtualClockPump.RunAsync(clock, master.ReadAsync(0x2000, big.Length, cts.Token)));

        var errWr = await VirtualClockPump.RunAsync(clock, master.InitWrite(0x8000, new byte[] { 1, 2, 3, 4 }, ct: cts.Token));
        Assert.Equal(AxiResponse.SlvErr, errWr.Response);
        var errRd = await VirtualClockPump.RunAsync(clock, master.InitRead(0x8000, 4, ct: cts.Token));
        Assert.Contains(AxiResponse.SlvErr, errRd.Responses);

        cts.Cancel();
        try { await ramTask; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task AxiLitePipelined_AxiStream_And_ApbWide_WithBackpressure_Work()
    {
        var clock = new VirtualProtocolClock(4_000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        // 1. AXI4-Lite pipelined
        var axilBus = new AxiLiteBus
        {
            Clock = clock,
            AwValid = new VirtualBitPin(clock),
            AwReady = new VirtualBitPin(clock),
            AwAddr = new VirtualWidePin(32, clock),
            WValid = new VirtualBitPin(clock),
            WReady = new VirtualBitPin(clock),
            WData = new VirtualWidePin(64, clock),
            WStrb = new VirtualWidePin(8, clock),
            BValid = new VirtualBitPin(clock),
            BReady = new VirtualBitPin(clock),
            BResp = new VirtualWidePin(2, clock),
            ArValid = new VirtualBitPin(clock),
            ArReady = new VirtualBitPin(clock),
            ArAddr = new VirtualWidePin(32, clock),
            RValid = new VirtualBitPin(clock),
            RReady = new VirtualBitPin(clock),
            RData = new VirtualWidePin(64, clock),
            RResp = new VirtualWidePin(2, clock)
        };
        using var axilMaster = new AxiLitePipelinedMaster(axilBus);
        var axilRam = new AxiLiteRam(axilBus, 4096) { AwPause = PauseGenerator.Periodic(2, 1) };
        var axilMon = new AxiLiteMonitor(axilBus);
        Task axilServe = axilRam.ServeAsync(cts.Token);
        Task axilMonTask = axilMon.MonitorAsync(cts.Token);

        var p1 = axilMaster.InitWrite(0x03, new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF }, ct: cts.Token);
        var p2 = axilMaster.InitWrite(0x20, Encoding.ASCII.GetBytes("AxiLite64"), ct: cts.Token);
        await VirtualClockPump.RunAsync(clock, Task.WhenAll(p1, p2));
        Assert.Equal([0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF], (await VirtualClockPump.RunAsync(clock, axilMaster.InitRead(0x03, 6, ct: cts.Token))).Data);
        Assert.Equal("AxiLite64"u8.ToArray(), await VirtualClockPump.RunAsync(clock, axilMaster.ReadAsync(0x20, 9, cts.Token)));
        Assert.True(axilMon.ObservedTransactions.Count >= 4);

        // 2. AXI-Stream with TKEEP/TID/TDEST/TUSER & Pause
        var axisBus = new AxiStreamBus
        {
            Clock = clock,
            TData = new VirtualWidePin(64, clock),
            TKeep = new VirtualWidePin(8, clock),
            TId = new VirtualWidePin(4, clock),
            TDest = new VirtualWidePin(4, clock),
            TUser = new VirtualWidePin(8, clock),
            TValid = new VirtualBitPin(clock),
            TReady = new VirtualBitPin(clock),
            TLast = new VirtualBitPin(clock)
        };
        using var axisSrc = new AxiStreamSource(axisBus) { Pause = PauseGenerator.Periodic(3, 1) };
        using var axisSink = new AxiStreamSink(axisBus) { Pause = PauseGenerator.Periodic(4, 1) };
        var axisMon = new AxiStreamMonitor(axisBus);
        Task axisMonTask = axisMon.MonitorAsync(cts.Token);

        var sparseFrame = new AxiStreamFrame(
            data: [10, 20, 30, 40, 50, 60, 70, 80, 90, 100],
            keep: [true, true, false, true, true, true, true, true, true, true],
            id: [3, 3, 3, 3, 3, 3, 3, 3, 3, 3],
            dest: [7, 7, 7, 7, 7, 7, 7, 7, 7, 7],
            user: [0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x22]);
        await axisSrc.SendAsync(sparseFrame, cts.Token);
        var recvFrame = await VirtualClockPump.RunAsync(clock, axisSink.RecvAsync(compact: true, cts.Token));
        Assert.Equal([10, 20, 40, 50, 60, 70, 80, 90, 100], recvFrame.Data);
        Assert.Equal(new BigInteger(3), recvFrame.Id![0]);
        Assert.Equal(new BigInteger(7), recvFrame.Dest![0]);
        Assert.True(axisMon.ObservedFrames.Count >= 1);

        // 3. APB3/APB4 wide master + RAM + Monitor
        var apbBus = new ApbBus
        {
            Clock = clock,
            PSel = new VirtualBitPin(clock),
            PEnable = new VirtualBitPin(clock),
            PWrite = new VirtualBitPin(clock),
            PAddr = new VirtualWidePin(16, clock),
            PWData = new VirtualWidePin(32, clock),
            PRData = new VirtualWidePin(32, clock),
            PReady = new VirtualBitPin(clock),
            PSlvErr = new VirtualBitPin(clock),
            PStrb = new VirtualWidePin(4, clock)
        };
        var apbMaster = new ApbWideMaster(apbBus);
        var apbRam = new ApbRam(apbBus, 4096) { WaitStates = PauseGenerator.Periodic(1, 1) };
        var apbMon = new ApbMonitor(apbBus);
        Task apbServe = apbRam.ServeAsync(cts.Token);
        Task apbMonTask = apbMon.MonitorAsync(cts.Token);

        await VirtualClockPump.RunAsync(clock, apbMaster.WriteAsync(0x11, new byte[] { 0x12, 0x34, 0x56 }, cts.Token));
        Assert.Equal([0x12, 0x34, 0x56], await VirtualClockPump.RunAsync(clock, apbMaster.ReadAsync(0x11, 3, cts.Token)));
        Assert.True(apbMon.ObservedTransactions.Count >= 2);

        cts.Cancel();
        try { await Task.WhenAll(axilServe, axilMonTask, axisMonTask, apbServe, apbMonTask); } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task DirectSimSession_DirectPinResolver_FromPrefix_DrivesInProcessAxiLiteModel()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var model = new ToyDirectAxiLiteModel();
        using var session = new DirectSimSession(model);
        var clock = new DirectProtocolClock(session, session.Port<W1>("s_axil_aclk"), halfPeriodPs: 5_000);
        var bus = AxiLiteBus.FromPrefix(session, clock, "s_axil");
        using var master = new AxiLitePipelinedMaster(bus);

        var wTask = master.InitWrite(0x04, new byte[] { 0x78, 0x56, 0x34, 0x12 }, ct: ct);
        await clock.RunUntilAsync(wTask, maxCycles: 200);
        Assert.Equal(AxiResponse.Okay, (await wTask).Response);

        var rTask = master.InitRead(0x04, 4, ct: ct);
        await clock.RunUntilAsync(rTask, maxCycles: 200);
        var rd = await rTask;
        Assert.Equal([0x78, 0x56, 0x34, 0x12], rd.Data);
    }

    sealed class ToyDirectAxiLiteModel : IDirectSimModel
    {
        readonly DirectWord64[] vals;
        readonly Dictionary<string, int> byName = new(StringComparer.OrdinalIgnoreCase);
        readonly uint[] regs = new uint[64];
        ulong prevClk;

        public IReadOnlyList<DirectSignalInfo> Signals { get; }
        public string BackendName => "toy-direct";
        public string ModelName => "toy_axil";
        public ulong Time { get; private set; }
        public bool GotFinish => false;

        public ToyDirectAxiLiteModel()
        {
            Signals =
            [
                new(0, "s_axil_aclk", 1, DirectPortDirection.Input),
                new(1, "s_axil_awvalid", 1, DirectPortDirection.Input),
                new(2, "s_axil_awready", 1, DirectPortDirection.Output),
                new(3, "s_axil_awaddr", 12, DirectPortDirection.Input),
                new(4, "s_axil_wvalid", 1, DirectPortDirection.Input),
                new(5, "s_axil_wready", 1, DirectPortDirection.Output),
                new(6, "s_axil_wdata", 32, DirectPortDirection.Input),
                new(7, "s_axil_wstrb", 4, DirectPortDirection.Input),
                new(8, "s_axil_bvalid", 1, DirectPortDirection.Output),
                new(9, "s_axil_bready", 1, DirectPortDirection.Input),
                new(10, "s_axil_bresp", 2, DirectPortDirection.Output),
                new(11, "s_axil_arvalid", 1, DirectPortDirection.Input),
                new(12, "s_axil_arready", 1, DirectPortDirection.Output),
                new(13, "s_axil_araddr", 12, DirectPortDirection.Input),
                new(14, "s_axil_rvalid", 1, DirectPortDirection.Output),
                new(15, "s_axil_rready", 1, DirectPortDirection.Input),
                new(16, "s_axil_rdata", 32, DirectPortDirection.Output),
                new(17, "s_axil_rresp", 2, DirectPortDirection.Output),
            ];
            vals = new DirectWord64[Signals.Count];
            foreach (var s in Signals)
            {
                byName[s.Name] = s.Id;
                vals[s.Id] = DirectWord64.FromUInt64(0, s.Width);
            }
            vals[2] = DirectWord64.FromUInt64(1, 1);  // awready
            vals[5] = DirectWord64.FromUInt64(1, 1);  // wready
            vals[12] = DirectWord64.FromUInt64(1, 1); // arready
        }

        public void TimeInc(ulong delta) => Time += delta;
        public void Final() { }
        public int SignalByName(string name) => byName.TryGetValue(name, out int id) ? id : -1;
        public DirectWord64 GetSignal(int id) => vals[id];
        public void PutSignal(int id, DirectWord64 value) => vals[id] = value;

        public void Eval()
        {
            ulong clk = vals[0].Value & 1UL;
            if (prevClk == 0 && clk == 1)
            {
                if (vals[8].Value == 1 && vals[9].Value == 1) vals[8] = DirectWord64.FromUInt64(0, 1);
                if (vals[14].Value == 1 && vals[15].Value == 1) vals[14] = DirectWord64.FromUInt64(0, 1);

                if (vals[1].Value == 1 && vals[4].Value == 1)
                {
                    int idx = (int)((vals[3].Value >> 2) & 0x3FUL);
                    uint wdata = (uint)vals[6].Value;
                    uint wstrb = (uint)vals[7].Value;
                    uint cur = regs[idx];
                    for (int b = 0; b < 4; b++)
                    {
                        if (((wstrb >> b) & 1U) != 0)
                        {
                            uint m = 0xFFU << (b * 8);
                            cur = (cur & ~m) | (wdata & m);
                        }
                    }
                    regs[idx] = cur;
                    vals[8] = DirectWord64.FromUInt64(1, 1);  // bvalid
                    vals[10] = DirectWord64.FromUInt64(0, 2); // OKAY
                }
                if (vals[11].Value == 1)
                {
                    int idx = (int)((vals[13].Value >> 2) & 0x3FUL);
                    vals[16] = DirectWord64.FromUInt64(regs[idx], 32);
                    vals[17] = DirectWord64.FromUInt64(0, 2);
                    vals[14] = DirectWord64.FromUInt64(1, 1); // rvalid
                }
            }
            prevClk = clk;
        }
    }
}
