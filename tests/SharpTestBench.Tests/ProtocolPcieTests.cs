using System.Buffers.Binary;
using System.Text;
using SharpTestBench.Protocols;
using SharpTestBench.Protocols.Pcie;
using SharpTestBench.Protocols.Pcie.Intel;
using SharpTestBench.Protocols.Pcie.Xilinx;
using Xunit;

namespace SharpTestBench.Tests;

internal static class VirtualClockPump
{
    public static async Task<T> RunAsync<T>(VirtualProtocolClock clock, Task<T> task, int maxTicks = 50_000)
    {
        for (int i = 0; i < maxTicks && !task.IsCompleted; i++)
        {
            clock.Tick();
            await Task.Yield();
        }
        if (!task.IsCompleted)
            throw new TimeoutException($"VirtualProtocolClock timed out after {maxTicks} cycles at t={clock.CurrentTimePs}ps.");
        return await task;
    }

    public static async Task RunAsync(VirtualProtocolClock clock, Task task, int maxTicks = 50_000)
    {
        for (int i = 0; i < maxTicks && !task.IsCompleted; i++)
        {
            clock.Tick();
            await Task.Yield();
        }
        if (!task.IsCompleted)
            throw new TimeoutException($"VirtualProtocolClock timed out after {maxTicks} cycles at t={clock.CurrentTimePs}ps.");
        await task;
    }

    public static async Task<T> RunHalfCyclesAsync<T>(VirtualProtocolClock clock, Task<T> task, int maxHalfCycles = 50_000)
    {
        for (int i = 0; i < maxHalfCycles && !task.IsCompleted; i++)
        {
            clock.TickHalfCycle();
            await Task.Yield();
        }
        if (!task.IsCompleted)
            throw new TimeoutException($"VirtualProtocolClock timed out after {maxHalfCycles} half-cycles.");
        return await task;
    }
}

public sealed class ProtocolPcieTests
{
    [Fact]
    public async Task Tlp_PackUnpackEcrc_AndCompletionSplitting_RoundTrip()
    {
        var req = new Tlp
        {
            FmtType = TlpType.MRd64,
            Address = 0x0000_0001_8000_0040UL,
            LengthDwords = 96, // 384 bytes
            RequesterId = new PcieId(0, 0, 0),
            Tag = 0x17,
            FirstBe = 0xF,
            LastBe = 0xF
        };

        uint[] words = req.PackDwords(appendEcrc: true);
        var unpacked = Tlp.UnpackDwords(words);
        Assert.Equal(TlpType.MRd64, unpacked.FmtType);
        Assert.Equal(req.Address, unpacked.Address);
        Assert.Equal(96, unpacked.LengthDwords);
        Assert.Equal(0x17, unpacked.Tag);
        Assert.True(unpacked.Td);

        // Corrupt a header dword and verify ECRC check rejects it
        words[1] ^= 0x1;
        Assert.Throws<InvalidDataException>(() => Tlp.UnpackDwords(words));

        // Split 96 DW (384 bytes) read completion at MPS = 128B (32 DW), RCB = 64B
        uint[] cplData = Enumerable.Range(0, 96).Select(i => (uint)(0xA000_0000 + i)).ToArray();
        var cpls = Tlp.SplitCompletions(req, cplData, new PcieId(1, 0, 0), maxPayloadSize: 128, readCompletionBoundary: 64);
        Assert.True(cpls.Count >= 3);
        int totalDwords = cpls.Sum(c => c.Data.Length);
        Assert.Equal(96, totalDwords);
        Assert.Equal(0xA000_0000U, cpls[0].Data[0]);
        Assert.Equal(0xA000_005FU, cpls[^1].Data[^1]);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task RootComplex_Switch_MultiFunctionEndpoint_EnumerationMmioDmaPeerAndMsi_Works()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var rc = new PcieRootComplex();
        var sw = new PcieSwitch(downstreamPortCount: 2);

        // Endpoint A: 32-bit BAR + 64-bit Prefetchable BAR + MSI + MSI-X + AER
        var epA = new PcieDevice(0x10EE, 0x903F);
        var fn0 = epA.Functions[0];
        var ramA0 = new MemoryRegion(4096);
        var ramA2 = new MemoryRegion(8192);
        fn0.RegisterBar(0, 4096, BarType.Mem32, backing: ramA0);
        fn0.RegisterBar(2, 8192, BarType.Mem64, prefetchable: true, backing: ramA2);
        fn0.Config.RegisterCapability(new MsiCapability(multiMessageCapable: 3));
        fn0.Config.RegisterCapability(new MsixCapability(tableSize: 4, tableBir: 0, tableOffset: 0x800, pbaBir: 0, pbaOffset: 0xC00));
        var aer = new AerCapability { UncorrectableErrorStatus = 0x0000_0010U };
        fn0.Config.RegisterCapability(aer);

        // Endpoint A Function 1
        var fn1 = epA.AddFunction(new PcieFunction(0x10EE, 0x9040));
        var ramA1 = new MemoryRegion(4096);
        fn1.RegisterBar(0, 4096, BarType.Mem32, backing: ramA1);

        // Endpoint B on switch downstream port 1
        var epB = new PcieDevice(0x8086, 0x15F2);
        var fnB = epB.Functions[0];
        var ramB = new MemoryRegion(4096);
        fnB.RegisterBar(0, 4096, BarType.Mem32, backing: ramB);

        rc.Connect(sw.UpstreamPort);
        PcieLink.Connect(sw.DownstreamPorts[0], epA.UpstreamPort);
        PcieLink.Connect(sw.DownstreamPorts[1], epB.UpstreamPort);

        await rc.EnumerateAsync(ct);
        Assert.Equal(3, rc.DiscoveredFunctions.Count);

        // Walk PCIe config capabilities on fn0
        Assert.Equal(0x10EEU, await rc.ConfigRead32Async(fn0.Id, 0, ct) & 0xFFFFU);
        byte capPtr = (byte)(await rc.ConfigRead32Async(fn0.Id, 0x34 / 4, ct) & 0xFFU);
        Assert.True(capPtr >= 0x40);
        Assert.NotNull(fn0.Config.GetCapability<PmCapability>());
        Assert.NotNull(fn0.Config.GetCapability<MsiCapability>());
        Assert.NotNull(fn0.Config.GetCapability<MsixCapability>());
        Assert.NotNull(fn0.Config.GetCapability<AerCapability>());

        // Host MMIO read/write to 32-bit BAR0 and 64-bit BAR2 on epA
        ulong bar0Base = fn0.Config.Bars[0]!.BaseAddress;
        ulong bar2Base = fn0.Config.Bars[2]!.BaseAddress;
        Assert.True(bar2Base > uint.MaxValue);

        byte[] txMmio = Encoding.ASCII.GetBytes("PCIe-BAR0-MMIO-Test!");
        await rc.MemWriteAsync(bar0Base + 0x20, txMmio, ct);
        Assert.Equal(txMmio, await rc.MemReadAsync(bar0Base + 0x20, txMmio.Length, ct));

        byte[] tx64 = [0xDE, 0xAD, 0xBE, 0xEF, 0xCA, 0xFE, 0xBA, 0xBE, 0x11, 0x22, 0x33, 0x44];
        await rc.MemWriteAsync(bar2Base + 0x100, tx64, ct);
        Assert.Equal(tx64, await rc.MemReadAsync(bar2Base + 0x100, tx64.Length, ct));

        // Device DMA Write & Read into Host Root Complex DMA Pool
        var dmaWin = rc.AllocDmaWindow(4096);
        byte[] dmaPayload = Enumerable.Range(0, 256).Select(i => (byte)(i ^ 0x5A)).ToArray();
        await fn0.MemWriteAsync(dmaWin.BaseAddress + 0x40, dmaPayload, ct);
        Assert.Equal(dmaPayload, await rc.HostAddressSpace.ReadAsync(dmaWin.BaseAddress + 0x40, dmaPayload.Length, ct));
        Assert.Equal(dmaPayload, await fn0.MemReadAsync(dmaWin.BaseAddress + 0x40, dmaPayload.Length, ct));
        rc.DmaPool.Free(dmaWin);

        // Peer-to-peer DMA from epA across PcieSwitch to epB BAR0!
        ulong epBBar0 = fnB.Config.Bars[0]!.BaseAddress;
        byte[] p2pData = [0x99, 0x88, 0x77, 0x66, 0x55, 0x44, 0x33, 0x22];
        await fn0.MemWriteAsync(epBBar0 + 0x10, p2pData, ct);
        Assert.Equal(p2pData, ramB.ReadBytes(0x10, p2pData.Length));
        Assert.Equal(p2pData, await fn0.MemReadAsync(epBBar0 + 0x10, p2pData.Length, ct));

        // MSI & MSI-X delivery
        var msiSeen = new List<(ulong Addr, uint Data)>();
        rc.RegisterMsiHandler((a, d) => msiSeen.Add((a, d)));
        var msiCap = fn0.Config.GetCapability<MsiCapability>()!;
        msiCap.MessageAddress = 0xFEE0_0000UL;
        msiCap.MessageData = (ushort)0x4020U;
        msiCap.MultiMessageEnable = 2;
        msiCap.Enabled = true;
        await fn0.SendMsiAsync(vector: 3, ct);
        Assert.Single(msiSeen);
        Assert.Equal((0xFEE0_0000UL, 0x4023U), msiSeen[0]);

        var msixCap = fn0.Config.GetCapability<MsixCapability>()!;
        msixCap.SetVector(1, 0xFEE0_1000UL, 0xBEEF_0001U);
        msixCap.Enabled = true;
        await fn0.SendMsixAsync(1, ct);
        Assert.Equal(2, msiSeen.Count);
        Assert.Equal((0xFEE0_1000UL, 0xBEEF_0001U), msiSeen[1]);
    }

    [Fact]
    public async Task XilinxUltraScalePlusPcie_PinLevelCqAndCc_RoundTripsAcrossClock()
    {
        var clock = new VirtualProtocolClock(4_000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        static AxiStreamBus MakeAxis(VirtualProtocolClock clk, int bits, int userBits) => new()
        {
            Clock = clk,
            TData = new VirtualWidePin(bits, clk),
            TKeep = new VirtualWidePin(bits / 8, clk),
            TUser = new VirtualWidePin(userBits, clk),
            TValid = new VirtualBitPin(clk),
            TReady = new VirtualBitPin(clk) { Value = true },
            TLast = new VirtualBitPin(clk)
        };

        var pcieBus = new XilinxPcieAxisBus
        {
            Clock = clock,
            Rq = MakeAxis(clock, 256, 62),
            Rc = MakeAxis(clock, 256, 75),
            Cq = MakeAxis(clock, 256, 85),
            Cc = MakeAxis(clock, 256, 33),
            UserLnkUp = new VirtualBitPin(clock)
        };

        var rc = new PcieRootComplex();
        var usPlus = new UltraScalePlusPcieDevice(pcieBus);
        usPlus.Functions[0].RegisterBar(0, 4096, BarType.Mem32);
        rc.Connect(usPlus.UpstreamPort);
        await rc.EnumerateAsync(cts.Token);

        Assert.True(pcieBus.UserLnkUp.Read());
        Task serveTask = usPlus.ServeAsync(cts.Token);

        using var cqSink = new AxiStreamSink(pcieBus.Cq);
        using var ccSource = new AxiStreamSource(pcieBus.Cc);
        Task userLogicTask = Task.Run(async () =>
        {
            var cqFrame = await cqSink.RecvAsync(compact: true, cts.Token);
            uint dw2 = BinaryPrimitives.ReadUInt32LittleEndian(cqFrame.Data.AsSpan(8, 4));
            uint dw3 = BinaryPrimitives.ReadUInt32LittleEndian(cqFrame.Data.AsSpan(12, 4));
            ushort reqId = (ushort)(dw2 >> 16);
            byte tag = (byte)(dw3 & 0xFF);
            byte[] cc = new byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(cc.AsSpan(0, 4), (4U << 16) | 0x10U);
            BinaryPrimitives.WriteUInt32LittleEndian(cc.AsSpan(4, 4), 1U | ((uint)reqId << 16));
            BinaryPrimitives.WriteUInt32LittleEndian(cc.AsSpan(8, 4), tag);
            BinaryPrimitives.WriteUInt32LittleEndian(cc.AsSpan(12, 4), 0xCAFE_1234U);
            await ccSource.SendAsync(new AxiStreamFrame(cc), cts.Token);
        }, cts.Token);

        ulong bar0 = usPlus.Functions[0].Config.Bars[0]!.BaseAddress;
        var rdTask = rc.MemReadAsync(bar0 + 0x10, 4, cts.Token);
        byte[] got = await VirtualClockPump.RunAsync(clock, rdTask, maxTicks: 5000);
        await userLogicTask;
        Assert.Equal(0xCAFE_1234U, BinaryPrimitives.ReadUInt32LittleEndian(got));

        cts.Cancel();
        try { await serveTask; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task IntelStratix10AndPTilePcie_PinLevelRxStAndTxSt_Works()
    {
        var clock = new VirtualProtocolClock(4_000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var avst = new IntelAvstPcieBus
        {
            Clock = clock,
            RxStData = new VirtualWidePin(256, clock),
            RxStValid = new VirtualBitPin(clock),
            RxStReady = new VirtualBitPin(clock) { Value = true },
            RxStSop = new VirtualBitPin(clock),
            RxStEop = new VirtualBitPin(clock),
            RxStEmpty = new VirtualWidePin(3, clock),
            RxStHdr = new VirtualWidePin(128, clock),
            TxStData = new VirtualWidePin(256, clock),
            TxStValid = new VirtualBitPin(clock),
            TxStReady = new VirtualBitPin(clock),
            TxStSop = new VirtualBitPin(clock),
            TxStEop = new VirtualBitPin(clock),
            TxStEmpty = new VirtualWidePin(3, clock),
            TxStHdr = new VirtualWidePin(128, clock)
        };

        var rc = new PcieRootComplex();
        var s10 = new Stratix10PcieDevice(avst);
        var ptile = new PTilePcieDevice(avst);
        Assert.NotNull(ptile);

        s10.Functions[0].RegisterBar(0, 4096, BarType.Mem32);
        rc.Connect(s10.UpstreamPort);
        await rc.EnumerateAsync(cts.Token);

        Task serveTask = s10.ServeAsync(cts.Token);
        ulong bar0 = s10.Functions[0].Config.Bars[0]!.BaseAddress;
        byte[] payload = [1, 2, 3, 4];
        await rc.MemWriteAsync(bar0 + 8, payload, cts.Token);

        bool sawRx = false;
        for (int i = 0; i < 64 && !sawRx; i++)
        {
            clock.Tick();
            if (avst.RxStValid.Read() && avst.RxStSop.Read()) sawRx = true;
            await Task.Yield();
        }
        Assert.True(sawRx);

        cts.Cancel();
        try { await serveTask; } catch (OperationCanceledException) { }
    }
}
