using System.Buffers.Binary;
using System.Numerics;
using SharpTestBench.Protocols;
using Xunit;

namespace SharpTestBench.Tests;

public sealed class ProtocolSerialAndExtraTests
{
    [Fact]
    public async Task UartSourceAndSink_Baud7E1_8O2_BreakAndErrors_Work()
    {
        var clock = new VirtualProtocolClock(1_000_000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var wire = new VirtualBitPin(clock) { Value = true };
        var cfg7E1 = new UartConfig { BaudRate = 50_000, DataBits = 7, Parity = UartParity.Even, StopBits = 1 };
        using var src = new UartSource(clock, wire, cfg7E1);
        using var sink = new UartSink(clock, wire, cfg7E1);

        src.WriteNowait("Hello"u8);
        byte[] rx = await VirtualClockPump.RunAsync(clock, sink.ReadAsync(5, throwOnError: true, cts.Token));
        Assert.Equal("Hello"u8.ToArray(), rx);
        Assert.Equal(0, sink.ParityErrorCount);
        Assert.Equal(0, sink.FramingErrorCount);

        src.SendBreakNowait(12);
        await VirtualClockPump.RunAsync(clock, src.WaitIdleAsync(cts.Token));
        for (int i = 0; i < 200 && sink.BreakCount == 0; i++)
        {
            clock.Tick();
            await Task.Yield();
        }
        Assert.True(sink.BreakCount >= 1);

        using var badSrc = new UartSource(clock, wire, new UartConfig { BaudRate = 50_000, DataBits = 7, Parity = UartParity.Odd, StopBits = 1 });
        badSrc.WriteByteNowait((byte)'A');
        var sym = await VirtualClockPump.RunAsync(clock, sink.ReadSymbolAsync(cts.Token));
        Assert.True(sym.ParityError);
        Assert.Equal(1, sink.ParityErrorCount);

        var tx2 = new VirtualBitPin(clock) { Value = true };
        var xcvr = new UartTransceiver(clock, tx2, tx2, ticksPerBit: 4, dataBits: 9, parity: UartParity.Odd, stopBits: 2);
        var rxWordTask = xcvr.ReceiveWordAsync(cts.Token);
        var txWordTask = xcvr.SendWordAsync(0x15A, cts.Token);
        await VirtualClockPump.RunAsync(clock, Task.WhenAll(rxWordTask, txWordTask));
        Assert.Equal(0x15A, await rxWordTask);
    }

    [Fact]
    public async Task I2cMasterAndMemory_RepeatedStart_10Bit_And_ClockStretching_Work()
    {
        var clock = new VirtualProtocolClock(5_000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var sclNet = new VirtualOpenDrainNet(clock);
        var sdaNet = new VirtualOpenDrainNet(clock);
        var mScl = sclNet.CreateDriver();
        var sScl = sclNet.CreateDriver();
        var mSda = sdaNet.CreateDriver();
        var sSda = sdaNet.CreateDriver();

        var masterBus = new I2cBus { Clock = clock, Scl = mScl, SclIn = sclNet, SdaOut = mSda, SdaIn = sdaNet };
        var master = new I2cMaster(masterBus);
        using var eeprom = new I2cMemory(clock, sclNet, sScl, sdaNet, sSda, address: 0x50, size: 256, addrWidth: 1)
        {
            ClockStretchCycles = 2
        };

        bool ack = await VirtualClockPump.RunAsync(clock, master.WriteTransactionAsync(0x50, new byte[] { 0x10, 0xDE, 0xAD, 0xBE, 0xEF }, cts.Token));
        Assert.True(ack);
        Assert.Equal([0xDE, 0xAD, 0xBE, 0xEF], eeprom.ReadMem(0x10, 4));

        byte[] readBack = await VirtualClockPump.RunAsync(clock, master.WriteReadTransactionAsync(0x50, new byte[] { 0x10 }, 4, cts.Token));
        Assert.Equal([0xDE, 0xAD, 0xBE, 0xEF], readBack);

        Assert.False(await VirtualClockPump.RunAsync(clock, master.WriteTransactionAsync(0x55, new byte[] { 0x00 }, cts.Token)));

        using var dev10 = new I2cMemory(clock, sclNet, sclNet.CreateDriver(), sdaNet, sdaNet.CreateDriver(), address: 0x2A5, size: 128, addrWidth: 1, tenBitAddressing: true);
        Assert.True(await VirtualClockPump.RunAsync(clock, master.WriteTransaction10BitAsync(0x2A5, new byte[] { 0x04, 0x55, 0x66 }, cts.Token)));
        byte[] read10 = await VirtualClockPump.RunAsync(clock, master.ReadTransaction10BitAsync(0x2A5, 2, cts.Token));
        Assert.Equal(2, read10.Length);
        Assert.Equal([0x55, 0x66], dev10.ReadMem(0x04, 2));
    }

    [Fact]
    public async Task SpiSlave_And_QspiFlashSlave_AllModes_Work()
    {
        var clock = new VirtualProtocolClock(4_000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        foreach (var mode in new[] { SpiMode.Mode0, SpiMode.Mode3 })
        {
            var spiBus = new SpiBus
            {
                Clock = clock,
                Sclk = new VirtualBitPin(clock),
                CsN = new VirtualBitPin(clock) { Value = true },
                Mosi = new VirtualBitPin(clock),
                Miso = new VirtualBitPin(clock)
            };
            using var slave = new SpiSlave(spiBus, mode: mode);
            slave.EnqueueTxBytes([0xA1, 0xB2]);
            var master = new SpiMaster(spiBus, mode: mode);

            byte[] rxM = await VirtualClockPump.RunAsync(clock, master.TransferAsync(new byte[] { 0x12, 0x34 }, cts.Token));
            Assert.Equal([0xA1, 0xB2], rxM);
            Assert.Equal(0x12U, await slave.ReadWordAsync(cts.Token));
            Assert.Equal(0x34U, await slave.ReadWordAsync(cts.Token));
        }

        var (qMasterBus, qSlaveBus, _) = QspiBus.CreateVirtualPair(clock);
        using var flash = new QspiFlashSlave(qSlaveBus, size: 8192);
        var qMaster = new QspiMaster(qMasterBus);

        Assert.Equal([0xEF, 0x40, 0x18], await VirtualClockPump.RunAsync(clock, qMaster.ReadJedecIdAsync(cts.Token)));
        await VirtualClockPump.RunAsync(clock, qMaster.WriteEnableAsync(cts.Token));
        Assert.Equal((byte)0x02, await VirtualClockPump.RunAsync(clock, qMaster.ReadStatusAsync(cts.Token)));

        byte[] pageData = Enumerable.Range(0, 16).Select(i => (byte)(0xC0 + i)).ToArray();
        await VirtualClockPump.RunAsync(clock, qMaster.PageProgramAsync(0x100, pageData, quad: true, cts.Token));
        Assert.Equal(pageData, await VirtualClockPump.RunAsync(clock, qMaster.ReadAsync(0x100, 16, QspiIoMode.Single111, fastRead: false, ct: cts.Token)));
        Assert.Equal(pageData, await VirtualClockPump.RunAsync(clock, qMaster.ReadAsync(0x100, 16, QspiIoMode.Single111, fastRead: true, ct: cts.Token)));
        Assert.Equal(pageData, await VirtualClockPump.RunAsync(clock, qMaster.ReadAsync(0x100, 16, QspiIoMode.QuadOut114, ct: cts.Token)));
        Assert.Equal(pageData, await VirtualClockPump.RunAsync(clock, qMaster.ReadAsync(0x100, 16, QspiIoMode.QuadIo144, ct: cts.Token)));

        await VirtualClockPump.RunAsync(clock, qMaster.WriteEnableAsync(cts.Token));
        await VirtualClockPump.RunAsync(clock, qMaster.SectorEraseAsync(0x100, cts.Token));
        byte[] erased = await VirtualClockPump.RunAsync(clock, qMaster.ReadAsync(0x100, 4, QspiIoMode.QuadIo144, ct: cts.Token));
        Assert.Equal([0xFF, 0xFF, 0xFF, 0xFF], erased);
    }

    [Fact]
    public async Task WishbonePipelined_TileLinkUH_And_TileLinkC_Coherence_Work()
    {
        var clock = new VirtualProtocolClock(4_000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var wbBus = new WishboneBus
        {
            Clock = clock,
            Adr = new VirtualWidePin(32, clock),
            DatOut = new VirtualWidePin(32, clock),
            DatIn = new VirtualWidePin(32, clock),
            We = new VirtualBitPin(clock),
            Sel = new VirtualWidePin(4, clock),
            Stb = new VirtualBitPin(clock),
            Cyc = new VirtualBitPin(clock),
            Ack = new VirtualBitPin(clock),
            Err = new VirtualBitPin(clock),
            Stall = new VirtualBitPin(clock),
            Cti = new VirtualWidePin(3, clock),
            Bte = new VirtualWidePin(2, clock)
        };
        var wbMaster = new WishbonePipelinedMaster(wbBus, pipelined: true);
        var wbRam = new WishboneRam(wbBus, size: 4096) { WaitStates = PauseGenerator.Periodic(2, 1) };
        var wbMon = new WishboneMonitor(wbBus);
        Task wbServe = wbRam.ServeAsync(cts.Token);
        Task wbMonTask = wbMon.MonitorAsync(cts.Token);

        await VirtualClockPump.RunAsync(clock, wbMaster.WriteAsync(0x40, "WishboneB4!!"u8.ToArray(), cts.Token));
        Assert.Equal("WishboneB4!!"u8.ToArray(), await VirtualClockPump.RunAsync(clock, wbMaster.ReadAsync(0x40, 12, cts.Token)));
        Assert.True(wbMon.ObservedTransactions.Count >= 6);

        var tlUhBus = new TileLinkUHBus
        {
            Clock = clock,
            AValid = new VirtualBitPin(clock),
            AReady = new VirtualBitPin(clock),
            AOpcode = new VirtualWidePin(3, clock),
            AParam = new VirtualWidePin(3, clock),
            ASize = new VirtualWidePin(4, clock),
            ASource = new VirtualWidePin(4, clock),
            AAddress = new VirtualWidePin(32, clock),
            AMask = new VirtualWidePin(8, clock),
            AData = new VirtualWidePin(64, clock),
            DValid = new VirtualBitPin(clock),
            DReady = new VirtualBitPin(clock),
            DOpcode = new VirtualWidePin(3, clock),
            DParam = new VirtualWidePin(2, clock),
            DSize = new VirtualWidePin(4, clock),
            DSource = new VirtualWidePin(4, clock),
            DData = new VirtualWidePin(64, clock)
        };
        using var tlUhSlave = new TileLinkUHSlave(tlUhBus, size: 4096);
        var tlUhMaster = new TileLinkUHMaster(tlUhBus);
        byte[] burstData = Enumerable.Range(0, 32).Select(i => (byte)(i + 1)).ToArray();
        await VirtualClockPump.RunAsync(clock, tlUhMaster.PutBurstAsync(0x100, log2Size: 5, burstData, cts.Token));
        Assert.Equal(burstData, await VirtualClockPump.RunAsync(clock, tlUhMaster.GetBurstAsync(0x100, log2Size: 5, cts.Token)));

        await VirtualClockPump.RunAsync(clock, tlUhMaster.WriteDwordAsync(0x200, 100U, ct: cts.Token));
        ulong prevAdd = await VirtualClockPump.RunAsync(clock, tlUhMaster.AtomicArithmeticAsync(0x200, TileLinkArithmeticParam.Add, 4, 25UL, cts.Token));
        Assert.Equal(100UL, prevAdd);
        Assert.Equal(125U, await VirtualClockPump.RunAsync(clock, tlUhMaster.ReadDwordAsync(0x200, ct: cts.Token)));
        ulong prevXor = await VirtualClockPump.RunAsync(clock, tlUhMaster.AtomicLogicalAsync(0x200, TileLinkLogicalParam.Xor, 4, 0xFFUL, cts.Token));
        Assert.Equal(125UL, prevXor);
        Assert.Equal(125U ^ 0xFFU, await VirtualClockPump.RunAsync(clock, tlUhMaster.ReadDwordAsync(0x200, ct: cts.Token)));

        var tlCBus = TileLinkCBus.CreateVirtual(clock);
        using var tlCSlave = new TileLinkCSlave(tlCBus, size: 4096);
        BinaryPrimitives.WriteUInt32LittleEndian(tlCSlave.Memory.Buffer.AsSpan(0x80, 4), 0x1122_3344U);
        using var tlCMaster = new TileLinkCMaster(tlCBus, sourceId: 1)
        {
            GetDirtyBlock = _ => [0xAA, 0xBB, 0xCC, 0xDD, 0, 0, 0, 0]
        };

        var (cap, line) = await VirtualClockPump.RunAsync(clock, tlCMaster.AcquireAsync(0x80, log2BlockBytes: 4, TileLinkGrowPermissions.NtoT, requestData: true, cts.Token));
        Assert.Equal(TileLinkCapPermissions.ToT, cap);
        Assert.Equal(0x1122_3344U, BinaryPrimitives.ReadUInt32LittleEndian(line!));

        var shrink = await VirtualClockPump.RunAsync(clock, tlCSlave.ProbeAsync(0x80, log2BlockBytes: 3, TileLinkCapPermissions.ToB, sourceId: 1, probeData: true, cts.Token));
        Assert.Equal(TileLinkShrinkPermissions.TtoB, shrink);
        Assert.Equal(1, tlCMaster.ProbesServiced);
        Assert.Equal(0xDDCC_BBAAU, BinaryPrimitives.ReadUInt32LittleEndian(tlCSlave.Memory.Buffer.AsSpan(0x80, 4)));

        await VirtualClockPump.RunAsync(clock, tlCMaster.ReleaseAsync(0x80, log2BlockBytes: 3, TileLinkShrinkPermissions.BtoN, ct: cts.Token));
        Assert.Equal(TileLinkCapPermissions.ToN, tlCSlave.Directory[0x80]);

        cts.Cancel();
        try { await Task.WhenAll(wbServe, wbMonTask); } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task Ahb_AvalonMm_And_AvalonSt_Work()
    {
        var clock = new VirtualProtocolClock(4_000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var ahbBus = AhbBus.CreateVirtual(clock, dataBits: 32);
        using var ahbRam = new AhbRam(ahbBus, size: 4096)
        {
            WaitStates = PauseGenerator.Periodic(2, 1),
            ErrorPredicate = a => a >= 0xF00
        };
        using var ahbMon = new AhbMonitor(ahbBus);
        var ahbMaster = new AhbMaster(ahbBus);

        byte[] ahbData = Enumerable.Range(0, 16).Select(i => (byte)(i * 3)).ToArray();
        await VirtualClockPump.RunAsync(clock, ahbMaster.WriteAsync(0x40, ahbData, cts.Token));
        Assert.Equal(ahbData, await VirtualClockPump.RunAsync(clock, ahbMaster.ReadAsync(0x40, 16, cts.Token)));

        var (_, errFlag) = await VirtualClockPump.RunAsync(clock, ahbMaster.TransferBurstAsync(0xF00, isWrite: false, sizeLog2: 2, AhbBurstType.Single, default, 1, cts.Token));
        Assert.True(errFlag);
        Assert.Contains(ahbMon.Transactions, t => t.Error);

        var avmmBus = AvalonMmBus.CreateVirtual(clock, dataBits: 32);
        using var avmmRam = new AvalonMmRam(avmmBus, size: 4096, readLatency: 2) { WaitRequestGenerator = PauseGenerator.Periodic(2, 1) };
        using var avmmMon = new AvalonMmMonitor(avmmBus);
        var avmmMaster = new AvalonMmMaster(avmmBus);
        byte[] mmData = "AvalonMM-Burst-Data!"u8.ToArray();
        await VirtualClockPump.RunAsync(clock, avmmMaster.WriteAsync(0x80, mmData, cts.Token));
        Assert.Equal(mmData, await VirtualClockPump.RunAsync(clock, avmmMaster.ReadAsync(0x80, mmData.Length, cts.Token)));
        Assert.True(avmmMon.Transactions.Count >= 2);

        var avstBus = AvalonStBus.CreateVirtual(clock, dataBits: 64);
        using var stSrc = new AvalonStSource(avstBus) { PauseGenerator = PauseGenerator.Periodic(3, 1) };
        using var stSink = new AvalonStSink(avstBus) { PauseGenerator = PauseGenerator.Periodic(4, 1) };
        using var stMon = new AvalonStMonitor(avstBus);

        byte[] pkt = Enumerable.Range(0, 19).Select(i => (byte)(0xE0 + i)).ToArray();
        stSrc.SendNowait(new AvalonStFrame(pkt, channel: 5, error: 1));
        var gotPkt = await VirtualClockPump.RunAsync(clock, stSink.RecvAsync(cts.Token));
        Assert.Equal(pkt, gotPkt.Data);
        Assert.Equal(5UL, gotPkt.Channel);
        Assert.Equal(1UL, gotPkt.Error);
        Assert.Single(stMon.Frames);
    }

    [Fact]
    public async Task Jtag_Can_UsbUtmi_Sram_Sdram_Ddr_And_HyperBus_Work()
    {
        var clock = new VirtualProtocolClock(4_000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(15));

        var jtagBus = JtagBus.CreateVirtual(clock);
        using var jtagSlave = new JtagTapSlave(jtagBus, idcode: 0x249511C3U, irLength: 5, idcodeOpcode: 0x01);
        jtagSlave.RegisterDr(irOpcode: 0x08, bitLength: 16, initialValue: 0xA55A);
        var jtagMaster = new JtagMaster(jtagBus);

        uint id = await VirtualClockPump.RunAsync(clock, jtagMaster.ReadIdcodeAsync(idcodeOpcode: 0x01, irLength: 5, cts.Token));
        Assert.Equal(0x249511C3U, id);
        await VirtualClockPump.RunAsync(clock, jtagMaster.ShiftIrAsync(0x08, 5, ct: cts.Token));
        BigInteger oldDr = await VirtualClockPump.RunAsync(clock, jtagMaster.ShiftDrAsync(0x1234, 16, ct: cts.Token));
        Assert.Equal(new BigInteger(0xA55A), oldDr);
        Assert.Equal(new BigInteger(0x1234), jtagSlave.GetDrValue(0x08));

        var (_, canBuses) = CanBus.CreateVirtualNetwork(clock, nodeCount: 2, ticksPerBit: 2);
        using var canA = new CanTransceiver(canBuses[0]);
        using var canB = new CanTransceiver(canBuses[1]);
        var fdFrame = new CanFrame(0x1234_567U, new byte[21], extended: true, fd: true, bitRateSwitch: false);
        Assert.Equal(CanTxResult.Success, await VirtualClockPump.RunAsync(clock, canA.TransmitAsync(fdFrame, cts.Token)));
        var gotFd = await VirtualClockPump.RunAsync(clock, canB.ReceiveAsync(cts.Token));
        Assert.True(gotFd.Extended && gotFd.Fd);
        Assert.Equal(24, gotFd.Data.Length);

        var txLow = canA.TransmitAsync(new CanFrame(0x010, [1, 2, 3]), cts.Token);
        var txHigh = canB.TransmitAsync(new CanFrame(0x700, [9, 8, 7]), cts.Token);
        await VirtualClockPump.RunAsync(clock, Task.WhenAll(txLow, txHigh));
        Assert.Equal(CanTxResult.Success, await txLow);
        Assert.Equal(CanTxResult.ArbitrationLost, await txHigh);

        var (uHostBus, uDevBus) = UtmiBus.CreateVirtualPair(clock);
        using var uDev = new UsbUtmiDevice(uDevBus);
        var uHost = new UsbUtmiHost(uHostBus);
        byte[] setupGetDesc = [0x80, 0x06, 0x00, 0x01, 0x00, 0x00, 0x12, 0x00];
        byte[] desc = await VirtualClockPump.RunAsync(clock, uHost.ControlTransferAsync(1, setupGetDesc, inLength: 18, ct: cts.Token));
        Assert.Equal(uDev.DeviceDescriptor, desc);
        Assert.Equal(UsbPid.Ack, await VirtualClockPump.RunAsync(clock, uHost.BulkOutAsync(1, 2, new byte[] { 0xAA, 0xBB, 0xCC }, ct: cts.Token)));
        Assert.True(uDev.TryDequeueBulkOut(2, out var bulkGot));
        Assert.Equal([0xAA, 0xBB, 0xCC], bulkGot);
        uDev.QueueBulkIn(1, [0x55, 0x66]);
        Assert.Equal([0x55, 0x66], await VirtualClockPump.RunAsync(clock, uHost.BulkInAsync(1, 1, cts.Token)));

        var sramBus = new SramBus
        {
            Clock = clock,
            CsN = new VirtualBitPin(clock) { Value = true },
            OeN = new VirtualBitPin(clock) { Value = true },
            WeN = new VirtualBitPin(clock) { Value = true },
            Addr = new VirtualWidePin(16, clock),
            DqIn = new VirtualWidePin(16, clock),
            DqOut = new VirtualWidePin(16, clock),
            DqOe = new VirtualBitPin(clock)
        };
        using var sram = new SramModel(sramBus, 4096);
        sramBus.CsN.Write(false); sramBus.WeN.Write(false); ((IWideVectorPin)sramBus.Addr).WriteUInt64(5); ((IWideVectorPin)sramBus.DqIn).WriteUInt64(0xCAFE);
        clock.Tick(); await Task.Yield();
        sramBus.WeN.Write(true); sramBus.OeN.Write(false);
        clock.Tick(); await Task.Yield();
        Assert.True(sramBus.DqOe.Read());
        Assert.Equal(0xCAFEUL, ((IWideVectorPin)sramBus.DqOut).ReadUInt64());

        var ddrBus = SdramBus.CreateVirtual(clock, dataBits: 16);
        using var ddr = new DdrMemoryModel(ddrBus, new DdrTiming { TrCd = 3, Trp = 3, Tras = 6, Cl = 2 });
        ddrBus.DriveCommand(false, false, false, false, 0, (2 << 4) | 3);
        clock.Tick();
        ddrBus.DriveCommand(false, false, true, true, bank: 1, addr: 0x0A);
        clock.Tick();
        ddrBus.DriveCommand(false, true, false, false, bank: 1, addr: 0x00);
        clock.Tick();
        Assert.True(ddr.TimingViolationCount >= 1);

        var (hbMasterPins, hbSlavePins) = HyperBusPins.CreateVirtualPair(clock);
        using var hbSlave = new HyperBusSlave(hbSlavePins, sizeBytes: 4096, latencyCycles: 3);
        var hbMaster = new HyperBusMaster(hbMasterPins);
        ushort[] reg0 = await VirtualClockPump.RunAsync(clock, hbMaster.ReadHalfWordsAsync(0, 1, registerSpace: true, latencyCycles: 3, ct: cts.Token));
        Assert.Equal((ushort)0x0C81, reg0[0]);
        await VirtualClockPump.RunAsync(clock, hbMaster.WriteHalfWordsAsync(0x10, new ushort[] { 0x1234, 0xABCD }, ct: cts.Token));
        ushort[] hbRead = await VirtualClockPump.RunAsync(clock, hbMaster.ReadHalfWordsAsync(0x10, 2, ct: cts.Token));
        Assert.Equal([0x1234, 0xABCD], hbRead);
    }
}
