using System.Numerics;
using System.Runtime.InteropServices;
using SharpTestBench;
using SharpTestBench.Protocols;
using Xunit;

public sealed class ExtendedFlagshipTests
{
    readonly struct W4 : IWidth { public static int Bits => 4; }

    [Fact]
    public async Task SpiUartAndI2cSerialProtocolBfmsTransferCorrectly()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var clk = new VirtualProtocolClock();

        // 1. SPI Mode 0 loopback (MOSI wired to MISO)
        var sclk = new VirtualBitPin(clk);
        var csn = new VirtualBitPin(clk);
        var loopback = new VirtualBitPin(clk);
        var spi = new SpiMaster(new SpiBus { Clock = clk, Sclk = sclk, CsN = csn, Mosi = loopback, Miso = loopback }, SpiMode.Mode0);

        byte[] tx = [0xA5, 0x3C, 0xFF];
        var spiTask = spi.TransferAsync(tx, ct);
        for (int i = 0; i < 400 && !spiTask.IsCompleted; i++) { clk.Tick(); await Task.Yield(); }
        byte[] rx = await spiTask;
        Assert.Equal(tx, rx);
        Assert.True(csn.Read()); // CS_N deasserted after transfer

        // 2. UART 8N1 loopback (TX wired to RX)
        var uartLine = new VirtualBitPin(clk) { Value = true };
        var uart = new UartTransceiver(clk, uartLine, uartLine, ticksPerBit: 4);
        var rxTask = uart.ReceiveByteAsync(ct);
        var txTask = uart.SendByteAsync(0x6B, ct);
        for (int i = 0; i < 200 && (!rxTask.IsCompleted || !txTask.IsCompleted); i++) { clk.Tick(); await Task.Yield(); }
        await txTask;
        Assert.Equal((byte)0x6B, await rxTask);

        // 3. I2C 7-bit write with slave ACK (SdaIn pulled low during ACK phase when SdaOut released)
        var scl = new VirtualBitPin(clk);
        var sdaOut = new VirtualBitPin(clk);
        var sdaAck = new VirtualBitPin(clk) { Value = false }; // always ACK low
        var i2c = new I2cMaster(new I2cBus { Clock = clk, Scl = scl, SdaOut = sdaOut, SdaIn = sdaAck });
        var i2cTask = i2c.WriteTransactionAsync(0x50, new byte[] { 0x12, 0x34 }, ct);
        for (int i = 0; i < 400 && !i2cTask.IsCompleted; i++) { clk.Tick(); await Task.Yield(); }
        Assert.True(await i2cTask);
    }

    [Fact]
    public async Task TileLinkUlAndEthernetFrameAndUvmLiteWorkEndToEnd()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var clk = new VirtualProtocolClock();
        var bus = new TileLinkULBus<W32, W32, W4, W4>
        {
            Clock = clk,
            AOpcode = new VirtualVectorPin<TileLinkOpcodeWidth>(clk),
            ASource = new VirtualVectorPin<W4>(clk),
            AAddress = new VirtualVectorPin<W32>(clk),
            AMask = new VirtualVectorPin<W4>(clk),
            AData = new VirtualVectorPin<W32>(clk),
            AValid = new VirtualBitPin(clk),
            AReady = new VirtualBitPin(clk),
            DOpcode = new VirtualVectorPin<TileLinkOpcodeWidth>(clk),
            DSource = new VirtualVectorPin<W4>(clk),
            DData = new VirtualVectorPin<W32>(clk),
            DDenied = new VirtualBitPin(clk),
            DValid = new VirtualBitPin(clk),
            DReady = new VirtualBitPin(clk)
        };

        var master = new TileLinkULMaster<W32, W32, W4, W4>(bus);
        var slave = new TileLinkULSlave<W32, W32, W4, W4>(bus);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var slaveTask = slave.ServeAsync(cts.Token);

        async Task<T> Run<T>(Task<T> op)
        {
            for (int i = 0; i < 100 && !op.IsCompleted; i++) { clk.Tick(); await Task.Yield(); }
            return await op;
        }

        var putFull = await Run(master.PutAsync(0x200, 0xCAFEBABEUL, source: 3, ct: cts.Token));
        Assert.Equal(TileLinkDOpcode.AccessAck, putFull.Opcode);
        Assert.Equal(3UL, putFull.Source);

        var putPartial = await Run(master.PutAsync(0x200, 0x00110022UL, source: 4, byteMask: 0b0101UL, ct: cts.Token));
        Assert.Equal(TileLinkDOpcode.AccessAck, putPartial.Opcode);

        var get = await Run(master.GetAsync(0x200, source: 7, ct: cts.Token));
        Assert.Equal(TileLinkDOpcode.AccessAckData, get.Opcode);
        Assert.Equal(7UL, get.Source);
        Assert.Equal(0xCA11BA22UL, get.Data);

        cts.Cancel();
        try { await slaveTask; } catch (OperationCanceledException) { }

        // Ethernet II frame + IEEE 802.3 CRC-32 FCS verification
        var frame = new EthernetFrame(
            [0x00, 0x11, 0x22, 0x33, 0x44, 0x55],
            [0x66, 0x77, 0x88, 0x99, 0xAA, 0xBB],
            0x0800,
            [0xDE, 0xAD, 0xBE, 0xEF]);
        byte[] wire = frame.ToWireBytes(includePreambleAndSfd: true);
        Assert.Equal(8 + 64, wire.Length);
        var parsed = EthernetFrame.FromWireBytes(wire);
        Assert.Equal(frame.DestinationMac, parsed.DestinationMac);
        Assert.Equal(frame.EtherType, parsed.EtherType);
        Assert.Equal(0xDE, parsed.Payload[0]);

        wire[^1] ^= 0x01; // corrupt FCS
        Assert.Throws<InvalidDataException>(() => EthernetFrame.FromWireBytes(wire));

        // UVM-lite TransactionDriver + OutOfOrderScoreboard + VirtualSequencer
        var sb = new OutOfOrderScoreboard<int, string, string>(StringComparer.Ordinal.Equals);
        var driver = new TransactionDriver<(int Id, string Payload)>((tx, _) =>
        {
            sb.Observe(tx.Id, tx.Payload);
            return Task.CompletedTask;
        });

        sb.Expect(1, "alpha");
        sb.Expect(2, "beta");
        var vseq = new VirtualSequencer()
            .Add("drive-out-of-order", async token =>
            {
                await driver.EnqueueAsync((2, "beta"), token);
                await driver.EnqueueAsync((1, "alpha"), token);
                driver.Complete();
            })
            .Add("drain-driver", driver.RunAsync);
        await vseq.RunAllParallelAsync(ct);
        sb.VerifyDrained();
        Assert.Equal(2, sb.MatchedCount);
        Assert.Equal(2, driver.DrivenCount);
    }

    static class SampleDpiExports
    {
        [UnmanagedCallersOnly(EntryPoint = "stb_test_add")]
        public static uint Add(uint a, uint b) => a + b;
    }

    [Fact]
    public void DpiBridgeRoundTripsFourStateSvLogicVecAndEmitsSvImports()
    {
        // Mix of 0, 1, X, Z across both low and high 32-bit chunks of a 64-bit word.
        var word = new DirectWord64(
            Value: 0x0000_FFFF_0000_00F0UL,
            Unknown: 0x00FF_0000_0000_0F00UL,
            HighZ: 0xFF00_0000_0000_F000UL,
            Width: 64);

        Span<SvLogicVecVal> sv = stackalloc SvLogicVecVal[2];
        DpiBridge.ToSvLogicVec(word, sv);
        var restored = DpiBridge.FromSvLogicVec(sv, 64);
        Assert.Equal(word, restored);

        // Also round-trip LogicVector<W32> (Unknown = X|Z, HighZ = Z subset).
        var lv = new LogicVector<W32>(new BigInteger(0x0000_00F0U), new BigInteger(0x0000_FF00U), new BigInteger(0x0000_F000U));
        var svArr = DpiBridge.ToSvLogicVec(lv);
        var lvBack = DpiBridge.FromSvLogicVec<W32>(svArr);
        Assert.Equal(lv.Value, lvBack.Value);
        Assert.Equal(lv.Unknown, lvBack.Unknown);
        Assert.Equal(lv.HighZ, lvBack.HighZ);

        // Emit SystemVerilog import "DPI-C" declaration.
        string svHeader = DpiBridge.GenerateSystemVerilogImports(typeof(SampleDpiExports));
        Assert.Contains("import \"DPI-C\" function int unsigned stb_test_add(input int unsigned a, input int unsigned b);", svHeader, StringComparison.Ordinal);
    }

    sealed class BuggyFsmModel : IDirectSimModel
    {
        static readonly IReadOnlyList<DirectSignalInfo> Sigs =
        [
            new(0, "clk", 1, DirectPortDirection.Input),
            new(1, "cmd", 4, DirectPortDirection.Input),
            new(2, "state", 4, DirectPortDirection.Output)
        ];

        ulong clk, cmd, state, prevClk;
        public string BackendName => "velosim-direct";
        public string ModelName => "buggy_fsm";
        public IReadOnlyList<DirectSignalInfo> Signals => Sigs;
        public ulong Time { get; private set; }
        public bool GotFinish => false;
        public bool SupportsCheckpoint => true;
        public void TimeInc(ulong d) => Time += d;
        public void Final() { }
        public int SignalByName(string n) => n switch { "clk" => 0, "cmd" => 1, "state" => 2, _ => -1 };
        public DirectWord64 GetSignal(int id) => id switch
        {
            0 => DirectWord64.FromUInt64(clk, 1),
            1 => DirectWord64.FromUInt64(cmd, 4),
            _ => DirectWord64.FromUInt64(state, 4)
        };
        public void PutSignal(int id, DirectWord64 v) { if (id == 0) clk = v.Value & 1; else if (id == 1) cmd = v.Value & 0xF; else state = v.Value & 0xF; }

        public void Eval()
        {
            if (prevClk == 0 && clk == 1)
            {
                // Deliberate multi-step bug: cmd=1 -> state=1, then cmd=2 -> state=2, then cmd=3 -> state=0xF (illegal!).
                if (state == 0 && cmd == 1) state = 1;
                else if (state == 1 && cmd == 2) state = 2;
                else if (state == 2 && cmd == 3) state = 0xF;
            }
            prevClk = clk;
        }

        public void SaveCheckpoint(string path) => File.WriteAllBytes(path, [(byte)state, (byte)prevClk]);
        public void RestoreCheckpoint(string path) { byte[] b = File.ReadAllBytes(path); state = b[0]; prevClk = b[1]; }
    }

    [Fact]
    public async Task ParallelRtlFuzzerFindsMultiStepBugAcrossWorkersAndShrinksToMinimalReproducer()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var fuzzer = new ParallelRtlFuzzer<BuggyFsmModel, int>(
            modelFactory: _ => new BuggyFsmModel(),
            randomInput: rng => rng.Next(0, 4),
            mutateInput: (rng, _) => rng.Next(0, 4),
            applyAndCollectBins: (session, cmd) =>
            {
                var clk = session.Port<W1>("clk");
                var cmdPort = session.Port<W4>("cmd");
                var statePort = session.Port<W4>("state");
                cmdPort.Write(new UInt<W4>((ulong)cmd));
                session.TickClock(clk);
                ulong st = (ulong)statePort.ReadUInt().Value;
                if (st == 0xF) throw new InvalidOperationException("Reached illegal FSM state 0xF!");
                return [$"state:{st}", $"cmd:{cmd}"];
            });

        var report = await fuzzer.RunAsync(new FuzzConfig(WorkerCount: 4, IterationsPerWorker: 200, SequenceLength: 16, MasterSeed: 1337), ct);
        Assert.True(report.FoundFailure);
        Assert.Contains("0xF", report.FailureMessage, StringComparison.Ordinal);
        Assert.NotNull(report.MinimizedFailingSequence);
        // Must shrink all the way down to the exact 3-step trigger [1, 2, 3]!
        Assert.Equal([1, 2, 3], report.MinimizedFailingSequence!);
        Assert.Contains("MinimizedFuzzReproducer", report.ReproducerCode, StringComparison.Ordinal);
    }
}
