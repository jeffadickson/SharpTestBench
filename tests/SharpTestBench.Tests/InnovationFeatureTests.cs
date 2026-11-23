using SharpTestBench;
using SharpTestBench.Protocols;
using Xunit;

public sealed class InnovationFeatureTests
{
    [Fact]
    public void BitConstraintRespectsRangesAlignmentAndCorners()
    {
        var rng = new SimRandom(42);
        var constraint = new BitConstraint<W16>()
            .Range(0x100, 0x1FF, weight: 5)
            .AlignedToPowerOfTwo(2)
            .Where(v => v.Value != 0x104);

        for (int i = 0; i < 200; i++)
        {
            var value = constraint.Sample(rng);
            Assert.InRange((ulong)value.Value, 0x100UL, 0x1FFUL);
            Assert.Equal(0UL, (ulong)(value.Value & 3));
            Assert.NotEqual(0x104UL, (ulong)value.Value);
        }
    }

    [Fact]
    public void CoverageGuidedGeneratorClosesRareBinsRapidly()
    {
        var coverage = new FunctionalCoverage();
        CoverageBin<int>[] bins =
        [
            new("low", v => v is >= 0 and < 50),
            new("mid", v => v is >= 50 and < 95),
            new("rare-corner", v => v == 99)
        ];
        var point = coverage.AddPoint("payload-class", bins);
        var guided = new CoverageGuidedGenerator<int>(r => r.Next(100), point, bins, probeBudget: 64);

        var rng = new SimRandom(1337);
        for (int i = 0; i < 15; i++)
        {
            int tx = guided.Next(rng);
            point.Sample(tx);
            if (point.Snapshot().Percent == 100.0) break;
        }

        Assert.Equal(100.0, point.Snapshot().Percent);
        Assert.True(guided.Stats.TargetedHits >= 3);
    }

    [Fact]
    public async Task SequenceShrinkerMinimizesFailingSequenceAndFormatsReproducer()
    {
        // Build a 160-step sequence containing a hidden 2-step bug trigger (step 42 followed later by step 99).
        var original = Enumerable.Range(1, 160).Select(i => i == 40 ? 42 : i == 117 ? 99 : i * 3).ToArray();

        static Task<bool> Oracle(IReadOnlyList<int> seq)
        {
            int first = -1;
            for (int i = 0; i < seq.Count; i++)
            {
                if (seq[i] == 42 && first < 0) first = i;
                else if (seq[i] == 99 && first >= 0) return Task.FromResult(true);
            }
            return Task.FromResult(false);
        }

        var shrunk = await SequenceShrinker.ShrinkAsync(original, Oracle);
        Assert.Equal(160, shrunk.OriginalLength);
        Assert.Equal([42, 99], shrunk.MinimalSequence);
        Assert.True(shrunk.Evaluations < 120);

        string code = SequenceShrinker.FormatReproducer("BugRepro", 77, shrunk.MinimalSequence, step => step.ToString());
        Assert.Contains("[SimTest]", code, StringComparison.Ordinal);
        Assert.Contains("origin seed: 77", code, StringComparison.Ordinal);
        Assert.Contains("42,", code, StringComparison.Ordinal);
        Assert.Contains("99,", code, StringComparison.Ordinal);
    }

    [Fact]
    public void TemporalMonitorChecksOverlappingObligationsStabilityAndExportsGtkWave()
    {
        // Channels: 0=req, 1=ack, 2=valid, 3=ready, 4=data
        var monitor = new TemporalMonitor(["req", "ack", "valid", "ready", "data"], historyDepth: 8)
            .ImpliesWithin("req_ack", f => f.High(0), f => f.High(1), minCycles: 1, maxCycles: 2)
            .StableWhile("valid_data_stable", channelIndex: 4, holdPredicate: f => f.High(2) && !f.High(3))
            .Never("no_illegal_magic", f => f[4] == 0xDEAD);

        // Passing cycles: req at 0 -> ack at 2; valid & !ready at 1 holds data=0xAA through cycle 2.
        monitor.Step(0, [1, 0, 0, 0, 0x00]);
        monitor.Step(1, [0, 0, 1, 0, 0xAA]);
        monitor.Step(2, [0, 1, 1, 1, 0xAA]);
        monitor.AssertNoPendingObligations();

        // Trigger a stability violation on cycle 4 while valid=1, ready=0.
        monitor.Step(3, [0, 0, 1, 0, 0x55]);
        var ex = Assert.Throws<TemporalAssertionException>(() => monitor.Step(4, [0, 0, 1, 0, 0x66]));
        Assert.Equal("valid_data_stable", ex.PropertyName);
        Assert.Equal(4UL, ex.ViolationCycle);
        Assert.Equal(3UL, ex.ObligationStartCycle);
        Assert.True(ex.History.Count >= 2);
        Assert.Contains("0x55", ex.Message, StringComparison.Ordinal);

        string gtkw = ex.ExportGtkWaveSaveFile("build/sim.vcd", "top");
        Assert.Contains("[dumpfile] \"build/sim.vcd\"", gtkw, StringComparison.Ordinal);
        Assert.Contains("top.data", gtkw, StringComparison.Ordinal);
        Assert.Contains("valid_data_stable_fail@4", gtkw, StringComparison.Ordinal);
    }

    sealed class InMemoryStateBackend : ISimStateBackend
    {
        ulong nextId = 1;
        readonly Dictionary<ulong, int> snapshots = new();
        public int RegisterValue { get; set; }
        public int ActiveSnapshots => snapshots.Count;
        public bool IsSupported => true;
        public ulong Save() { ulong id = nextId++; snapshots[id] = RegisterValue; return id; }
        public void Restore(ulong snapshotId) => RegisterValue = snapshots[snapshotId];
        public void Discard(ulong snapshotId) => snapshots.Remove(snapshotId);
    }

    [Fact]
    public async Task StateCheckpointForksFaultExperimentsAndRestoresCleanly()
    {
        var backend = new InMemoryStateBackend { RegisterValue = 0x1234 };
        var manager = new StateCheckpointManager(backend);
        Assert.True(manager.IsSupported);

        using (var postBoot = manager.Save("post-boot"))
        {
            var outcomes = await manager.RunForkedAsync(postBoot,
            [
                ("nominal", () => { backend.RegisterValue += 1; return Task.FromResult(backend.RegisterValue); }),
                ("bitflip_fault", () => { backend.RegisterValue ^= 0xFF; throw new InvalidOperationException("ECC detected fault"); }),
                ("clean_reentry", () => Task.FromResult(backend.RegisterValue))
            ]);

            Assert.Equal(3, outcomes.Count);
            Assert.True(outcomes[0].Succeeded);
            Assert.Equal(0x1235, outcomes[0].Result);
            Assert.False(outcomes[1].Succeeded);
            Assert.Contains("ECC", outcomes[1].Error!.Message, StringComparison.Ordinal);
            Assert.True(outcomes[2].Succeeded);
            Assert.Equal(0x1234, outcomes[2].Result); // Restored exact post-boot state after fault!
            Assert.Equal(0x1234, backend.RegisterValue);
        }
        Assert.Equal(0, backend.ActiveSnapshots);
    }

    [Fact]
    public void CapabilitiesAndDirectAotHostPlanHonorConservativeContracts()
    {
        var verilator = SimulatorCapabilities.Describe("Verilator 5.048", 479);
        Assert.Equal(CapabilityStatus.Conditional, verilator[SimulatorFeature.NativeStreamBridge].Status);
        Assert.Equal(CapabilityStatus.Conditional, verilator[SimulatorFeature.StateCheckpoint].Status);

        var icarus = SimulatorCapabilities.Describe("Icarus Verilog 12.0", 479);
        Assert.Equal(CapabilityStatus.Conditional, icarus[SimulatorFeature.NativeStreamBridge].Status);
        Assert.Equal(CapabilityStatus.Unsupported, icarus[SimulatorFeature.StateCheckpoint].Status);

        var tests = new DirectAotTest[]
        {
            new("B", "Suite.B", _ => Task.CompletedTask, Stage: 1),
            new("A", "Suite.A", _ => Task.CompletedTask, Stage: 0),
        };
        var plan = DirectAotHost.Plan(tests, baseSeed: 17, filter: "B");
        Assert.Single(plan);
        Assert.Equal("B", plan[0].Test.Name);
        Assert.Equal(DirectAotHost.Plan(tests, baseSeed: 17, filter: "B")[0].Seed, plan[0].Seed);
    }

    [Fact]
    public async Task ProtocolVipBfmsExecuteAxiStreamAxiLiteApbWishboneAndScoreboard()
    {
        // 1. AXI-Stream Master <-> Slave with periodic backpressure + Scoreboard
        var axisClock = new VirtualProtocolClock();
        VirtualBitPin tvalid = new(axisClock), tready = new(axisClock), tlast = new(axisClock);
        VirtualVectorPin<W16> tdata = new(axisClock);
        var master = new AxiStreamMaster<W16>(axisClock, tvalid, tready, tdata, tlast);
        var slave = new AxiStreamSlave<W16>(axisClock, tvalid, tready, tdata, tlast, BackpressurePolicy.Periodic(1, 2));
        var scoreboard = new ProtocolScoreboard<AxiStreamBeat<W16>>();
        UInt<W16>[] payload = [new(0x1111), new(0x2222), new(0x3333)];
        for (int i = 0; i < payload.Length; i++) scoreboard.Expect(new(payload[i], i == payload.Length - 1));

        var sendTask = master.SendPacketAsync(payload, Xunit.TestContext.Current.CancellationToken);
        var recvTask = slave.ReceiveBeatsAsync(3, Xunit.TestContext.Current.CancellationToken);
        for (int c = 0; c < 30 && (!sendTask.IsCompleted || !recvTask.IsCompleted); c++) { axisClock.Tick(); await Task.Yield(); }
        Assert.True(sendTask.IsCompletedSuccessfully);
        Assert.True(recvTask.IsCompletedSuccessfully);
        await sendTask;
        foreach (var beat in await recvTask) scoreboard.Observe(beat);
        scoreboard.AssertDrained();
        Assert.Equal(3, scoreboard.Matched);

        // 2. AXI4-Lite Write + Read against a virtual register file
        var axiClock = new VirtualProtocolClock();
        VirtualBitPin awv = new(axiClock), awr = new(axiClock) { Value = true }, wv = new(axiClock), wr = new(axiClock) { Value = true }, bv = new(axiClock), br = new(axiClock);
        VirtualBitPin arv = new(axiClock), arr = new(axiClock) { Value = true }, rv = new(axiClock), rr = new(axiClock);
        VirtualVectorPin<W8> awaddr = new(axiClock), araddr = new(axiClock);
        VirtualVectorPin<W32> wdata = new(axiClock), rdata = new(axiClock);
        VirtualVectorPin<W4> wstrb = new(axiClock);
        VirtualVectorPin<AxiRespWidth> bresp = new(axiClock), rresp = new(axiClock);
        var axi = new AxiLiteMaster<W8, W32, W4>(new(axiClock, awv, awr, awaddr, wv, wr, wdata, wstrb, bv, br, bresp, arv, arr, araddr, rv, rr, rdata, rresp));
        var mem = new Dictionary<ulong, ulong>();
        ulong pendingAddr = 0, pendingData = 0;
        bool gotAw = false, gotW = false;

        var wrTask = axi.WriteAsync(new UInt<W8>(0x08), new UInt<W32>(0xCAFEBABE), cancellation: Xunit.TestContext.Current.CancellationToken);
        for (int c = 0; c < 10 && !wrTask.IsCompleted; c++)
        {
            axiClock.Tick(() =>
            {
                if (awv.Value && awr.Value) { pendingAddr = (ulong)awaddr.Value.Value; gotAw = true; }
                if (wv.Value && wr.Value) { pendingData = (ulong)wdata.Value.Value; gotW = true; }
                if (gotAw && gotW) { mem[pendingAddr] = pendingData; bv.Value = true; bresp.Value = new(0); }
            });
            await Task.Yield();
        }
        Assert.True(wrTask.IsCompletedSuccessfully);
        Assert.Equal(AxiResponse.Okay, await wrTask);

        var rdTask = axi.ReadAsync(new UInt<W8>(0x08), Xunit.TestContext.Current.CancellationToken);
        for (int c = 0; c < 10 && !rdTask.IsCompleted; c++)
        {
            axiClock.Tick(() =>
            {
                if (arv.Value && arr.Value) { rdata.Value = new(mem[(ulong)araddr.Value.Value]); rresp.Value = new(0); rv.Value = true; }
            });
            await Task.Yield();
        }
        Assert.True(rdTask.IsCompletedSuccessfully);
        var readRes = await rdTask;
        Assert.Equal(AxiResponse.Okay, readRes.Response);
        Assert.Equal(0xCAFEBABEUL, (ulong)readRes.Data.Value);

        // 3. APB Master with 2 wait states + Wishbone Master with ACK
        var apbClock = new VirtualProtocolClock();
        VirtualBitPin psel = new(apbClock), penable = new(apbClock), pwrite = new(apbClock), pready = new(apbClock), pslverr = new(apbClock);
        VirtualVectorPin<W8> paddr = new(apbClock); VirtualVectorPin<W16> pwdata = new(apbClock), prdata = new(apbClock);
        var apb = new ApbMaster<W8, W16>(new(apbClock, psel, penable, pwrite, paddr, pwdata, prdata, pready, pslverr));
        int waits = 0;
        var apbWrite = apb.WriteAsync(new UInt<W8>(4), new UInt<W16>(0x4242), Xunit.TestContext.Current.CancellationToken);
        for (int c = 0; c < 10 && !apbWrite.IsCompleted; c++)
        {
            apbClock.Tick(() =>
            {
                if (psel.Value && penable.Value) pready.Value = ++waits >= 2;
                else pready.Value = false;
            });
            await Task.Yield();
        }
        Assert.True(apbWrite.IsCompletedSuccessfully);
        Assert.False(await apbWrite);

        var wbClock = new VirtualProtocolClock();
        VirtualBitPin cyc = new(wbClock), stb = new(wbClock), we = new(wbClock), ack = new(wbClock), err = new(wbClock);
        VirtualVectorPin<W8> adr = new(wbClock); VirtualVectorPin<W16> datO = new(wbClock), datI = new(wbClock) { Value = new(0x7788) };
        var wb = new WishboneMaster<W8, W16>(new(wbClock, cyc, stb, we, adr, datO, datI, ack, err));
        var wbRead = wb.ReadAsync(new UInt<W8>(0x20), Xunit.TestContext.Current.CancellationToken);
        for (int c = 0; c < 10 && !wbRead.IsCompleted; c++)
        {
            wbClock.Tick(() => { ack.Value = cyc.Value && stb.Value; });
            await Task.Yield();
        }
        Assert.True(wbRead.IsCompletedSuccessfully);
        var (wbData, wbErr) = await wbRead;
        Assert.False(wbErr);
        Assert.Equal(0x7788UL, (ulong)wbData.Value);
    }
}
