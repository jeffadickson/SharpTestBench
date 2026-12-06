using System.Numerics;
using SharpTestBench.Protocols;
using SharpTestBench.Protocols.Ethernet;
using Xunit;

namespace SharpTestBench.Tests;

public sealed class ProtocolEthernetTests
{
    static byte[] MakeSampleMacPayload(int len = 60, byte seed = 0x10)
    {
        byte[] buf = new byte[len];
        Array.Fill(buf, (byte)0xFF, 0, 6);
        buf[6] = 0x02; buf[7] = 0x11; buf[8] = 0x22; buf[9] = 0x33; buf[10] = 0x44; buf[11] = 0x55;
        buf[12] = 0x08; buf[13] = 0x00;
        for (int i = 14; i < len; i++) buf[i] = (byte)(seed + i);
        return buf;
    }

    [Fact]
    public async Task Mii_And_MiiPhy_10M100M_RoundTrips()
    {
        var clock = new VirtualProtocolClock(4_000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var txData = new VirtualWidePin(4, clock);
        var txEn = new VirtualBitPin(clock);
        var txEr = new VirtualBitPin(clock);
        var rxData = new VirtualWidePin(4, clock);
        var rxDv = new VirtualBitPin(clock);
        var rxEr = new VirtualBitPin(clock);

        using var miiSrc = new MiiSource(txData, txEn, clock, txEr);
        using var miiSink = new MiiSink(rxData, rxDv, clock, rxEr);
        miiSink.Start();

        using var phy = new MiiPhy(
            rxData, rxEr, rxDv, clock,
            txData, txEr, txEn, clock,
            speed: 100e6);
        Assert.Equal(100e6, phy.SpeedHz);

        var frame = GmiiFrame.FromPayload(MakeSampleMacPayload(64, 0x22));
        miiSrc.SendNowait(frame);
        var rxTask = miiSink.RecvAsync(cts.Token);
        for (int i = 0; i < 10_000 && !rxTask.IsCompleted; i++)
        {
            clock.Tick(() =>
            {
                ((IWideVectorPin)rxData).WriteUInt64(((IWideVectorPin)txData).ReadUInt64());
                rxDv.Write(txEn.Read());
                rxEr.Write(txEr.Read());
            });
            await Task.Yield();
        }
        var got = await rxTask;
        Assert.Equal(frame.Data, got.Data);
        Assert.Equal(frame.GetPayload(), got.GetPayload());
    }

    [Fact]
    public async Task Gmii_FullGigabit_And_MiiCompatibilityMode_Works()
    {
        var clock = new VirtualProtocolClock(4_000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var data = new VirtualWidePin(8, clock);
        var en = new VirtualBitPin(clock);
        var er = new VirtualBitPin(clock);

        using var src = new GmiiSource(data, en, clock, er);
        using var sink = new GmiiSink(data, en, clock, er);
        sink.Start();

        var f1 = GmiiFrame.FromPayload(MakeSampleMacPayload(60, 0x33));
        src.SendNowait(f1);
        var rx1 = await VirtualClockPump.RunAsync(clock, sink.RecvAsync(cts.Token));
        Assert.Equal(f1.Data, rx1.Data);

        src.MiiMode = true;
        sink.MiiMode = true;
        var f2 = GmiiFrame.FromPayload(MakeSampleMacPayload(48, 0x44));
        src.SendNowait(f2);
        var rx2 = await VirtualClockPump.RunAsync(clock, sink.RecvAsync(cts.Token));
        Assert.Equal(f2.Data, rx2.Data);
    }

    [Fact]
    public async Task Rgmii_1GbpsDdr_And_100MbpsSdr_RoundTrips()
    {
        var clock = new VirtualProtocolClock(4_000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var data = new VirtualWidePin(4, clock);
        var ctl = new VirtualBitPin(clock);

        using var src = new RgmiiSource(data, ctl, clock) { DdrMode = true };
        using var sink = new RgmiiSink(data, ctl, clock) { DdrMode = true };
        sink.Start();

        var fDdr = GmiiFrame.FromPayload(MakeSampleMacPayload(60, 0x55));
        src.SendNowait(fDdr);
        var gotDdr = await VirtualClockPump.RunHalfCyclesAsync(clock, sink.RecvAsync(cts.Token));
        Assert.Equal(fDdr.Data, gotDdr.Data);

        src.DdrMode = false;
        sink.DdrMode = false;
        var fSdr = GmiiFrame.FromPayload(MakeSampleMacPayload(32, 0x66));
        src.SendNowait(fSdr);
        var gotSdr = await VirtualClockPump.RunAsync(clock, sink.RecvAsync(cts.Token));
        Assert.Equal(fSdr.Data, gotSdr.Data);
    }

    [Theory]
    [InlineData(32)]
    [InlineData(64)]
    public async Task Xgmii_SourceAndSink_MultiFrameWithDicAndIfg_RoundTrips(int widthBits)
    {
        var clock = new VirtualProtocolClock(3_200);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var data = new VirtualWidePin(widthBits, clock);
        var ctrl = new VirtualWidePin(widthBits / 8, clock);

        using var src = new XgmiiSource(data, ctrl, clock) { EnableDic = true, IfgBytes = 12 };
        using var sink = new XgmiiSink(data, ctrl, clock);
        sink.Start();

        var f1 = XgmiiFrame.FromPayload(MakeSampleMacPayload(63, 0x71));
        var f2 = XgmiiFrame.FromPayload(MakeSampleMacPayload(65, 0x82));
        src.SendNowait(f1);
        src.SendNowait(f2);

        var r1 = await VirtualClockPump.RunAsync(clock, sink.RecvAsync(cts.Token));
        var r2 = await VirtualClockPump.RunAsync(clock, sink.RecvAsync(cts.Token));
        Assert.Equal(f1.Data, r1.Data);
        Assert.Equal(f2.Data, r2.Data);
    }

    [Fact]
    public async Task PtpClock_And_EthMac_FcsAndTimestamps_Work()
    {
        var clock = new VirtualProtocolClock(3_200);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var todPin = new VirtualWidePin(96, clock);
        var relPin = new VirtualWidePin(64, clock);
        var ppsPin = new VirtualBitPin(clock);
        var ptp = new PtpClock(6.4m, clock, todPin, relPin, ppsPin);
        ptp.SetTime(10UL, 999_999_995U);
        ptp.StepCycle();
        Assert.True(ptp.Pps);
        Assert.Equal(11UL, ptp.Seconds);
        Assert.True(todPin.ReadBigInt() > BigInteger.Zero);

        ptp.DriftPpm = 50m;
        ptp.StepTime(123.5m);
        decimal before = (decimal)ptp.Nanoseconds + ptp.FractionalNs;
        ptp.StepCycle();
        decimal after = (decimal)ptp.Nanoseconds + ptp.FractionalNs;
        Assert.True(after > before + 6.4m);

        static AxiStreamBus MakeMacAxis(VirtualProtocolClock c) => new()
        {
            Clock = c,
            TData = new VirtualWidePin(64, c),
            TKeep = new VirtualWidePin(8, c),
            TUser = new VirtualWidePin(96, c),
            TValid = new VirtualBitPin(c),
            TReady = new VirtualBitPin(c) { Value = true },
            TLast = new VirtualBitPin(c)
        };

        var loopback = MakeMacAxis(clock);
        using var mac = new EthMac(loopback, loopback, ptpClock: ptp, enableFcs: true);
        byte[] frameBytes = MakeSampleMacPayload(60, 0x99);
        var txFrame = new EthMacFrame(frameBytes, txTag: 0x42);

        var sendTask = mac.SendRxAsync(txFrame, cts.Token);
        var recvTask = mac.RecvTxAsync(cts.Token);
        await VirtualClockPump.RunAsync(clock, Task.WhenAll(sendTask, recvTask));
        var captured = await recvTask;
        Assert.Equal(frameBytes, captured.Data);
        Assert.True(mac.TxTimestampEvents.Count >= 1);
    }

    [Fact]
    public async Task MdioMasterAndSlave_Clause22AndClause45_ReadWrite()
    {
        var clock = new VirtualProtocolClock(5_000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Xunit.TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        var mdc = new VirtualBitPin(clock);
        var mdioNet = new VirtualTriStateNet(1, clock, BigInteger.One);
        var masterDrv = mdioNet.CreateDriver(false);
        var slaveDrv = mdioNet.CreateDriver(false);

        var bus = new MdioBus
        {
            Clock = clock,
            Mdc = mdc,
            MdioOut = masterDrv,
            MdioIn = mdioNet,
            MdioOe = new DriveEnablePin(masterDrv)
        };

        var master = new MdioMaster(bus);
        var slave = new MdioSlave(clock, mdc, slaveDrv);
        slave.SetClause22(phy: 3, reg: 2, val: 0x0141);
        slave.SetClause45(port: 5, dev: 1, reg: 0x1002, val: 0xBEEF);
        Task slaveTask = slave.ServeAsync(cts.Token);

        ushort id1 = await VirtualClockPump.RunAsync(clock, master.ReadClause22Async(3, 2, cts.Token));
        Assert.Equal((ushort)0x0141, id1);

        await VirtualClockPump.RunAsync(clock, master.WriteClause22Async(3, 0, 0x1140, cts.Token));
        Assert.Equal((ushort)0x1140, slave.GetClause22(3, 0));

        await VirtualClockPump.RunAsync(clock, master.AddressClause45Async(5, 1, 0x1002, cts.Token));
        ushort c45Val = await VirtualClockPump.RunAsync(clock, master.ReadClause45Async(5, 1, postIncrement: true, cts.Token));
        Assert.Equal((ushort)0xBEEF, c45Val);

        await VirtualClockPump.RunAsync(clock, master.WriteClause45Async(5, 1, 0xCAFE, cts.Token));
        Assert.Equal((ushort)0xCAFE, slave.GetClause45(5, 1, 0x1003));

        cts.Cancel();
        try { await slaveTask; } catch (OperationCanceledException) { }
    }

    sealed class DriveEnablePin(VirtualTriStateDriver d) : IBitPin
    {
        public bool Read() => d.DriveEnabled;
        public void Write(bool value) => d.DriveEnabled = value;
    }
}
