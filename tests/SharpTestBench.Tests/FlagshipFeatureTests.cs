using System.Numerics;
using SharpTestBench;
using SharpTestBench.Protocols;
using Xunit;

public sealed class FlagshipFeatureTests
{
    // In-process VeloSim-shaped 4-state counter model implementing IDirectSimModel + binary checkpoints.
    sealed class MockVeloSimCounterModel : IDirectSimModel
    {
        static readonly IReadOnlyList<DirectSignalInfo> SigList =
        [
            new(0, "clk", 1, DirectPortDirection.Input, false, false),
            new(1, "rst", 1, DirectPortDirection.Input, false, false),
            new(2, "en", 1, DirectPortDirection.Input, false, false),
            new(3, "count", 8, DirectPortDirection.Output, false, false)
        ];

        readonly DirectWord64[] words =
        [
            DirectWord64.FromUInt64(0, 1),
            DirectWord64.FromUInt64(0, 1),
            DirectWord64.FromUInt64(0, 1),
            DirectWord64.FromUInt64(0, 8)
        ];
        readonly DirectWord64?[] forced = new DirectWord64?[4];
        bool prevClk;

        public string BackendName => "velosim-direct";
        public string ModelName => "counter8";
        public IReadOnlyList<DirectSignalInfo> Signals => SigList;
        public ulong Time { get; private set; }
        public bool GotFinish => false;
        public bool SupportsCheckpoint => true;

        public void TimeInc(ulong delta) => Time += delta;
        public void Final() { }

        public int SignalByName(string name)
        {
            for (int i = 0; i < SigList.Count; i++)
                if (string.Equals(SigList[i].Name, name, StringComparison.Ordinal)) return i;
            return -1;
        }

        public DirectWord64 GetSignal(int signalId) => forced[signalId] ?? words[signalId];
        public void PutSignal(int signalId, DirectWord64 value) => words[signalId] = value;
        public void ForceSignal(int signalId, DirectWord64 value) => forced[signalId] = value;
        public void ReleaseSignal(int signalId) => forced[signalId] = null;

        public void Eval()
        {
            bool clk = (GetSignal(0).Value & 1UL) != 0;
            bool rst = (GetSignal(1).Value & 1UL) != 0;
            bool en = (GetSignal(2).Value & 1UL) != 0;
            if (!prevClk && clk)
            {
                if (rst) words[3] = DirectWord64.FromUInt64(0, 8);
                else if (en) words[3] = DirectWord64.FromUInt64((words[3].Value + 1UL) & 0xFFUL, 8);
            }
            prevClk = clk;
        }

        public void SaveCheckpoint(string path)
        {
            using var bw = new BinaryWriter(File.Open(path, FileMode.Create, FileAccess.Write));
            bw.Write(0x50435356U); // "VSCP" magic matching VeloSim checkpoint.h
            bw.Write(Time);
            bw.Write(prevClk);
            foreach (var w in words) { bw.Write(w.Value); bw.Write(w.Unknown); bw.Write(w.HighZ); bw.Write(w.Width); }
        }

        public void RestoreCheckpoint(string path)
        {
            using var br = new BinaryReader(File.OpenRead(path));
            uint magic = br.ReadUInt32();
            if (magic != 0x50435356U) throw new InvalidDataException("Invalid VSCP magic.");
            Time = br.ReadUInt64();
            prevClk = br.ReadBoolean();
            for (int i = 0; i < words.Length; i++)
                words[i] = new DirectWord64(br.ReadUInt64(), br.ReadUInt64(), br.ReadUInt64(), br.ReadInt32());
        }
    }

    [Fact]
    public async Task DirectSimSessionSupportsTypedPortsCheckpointsAndParallelMultiCoreWorkers()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        using var session = new DirectSimSession(new MockVeloSimCounterModel());
        var clk = session.Port<W1>("clk");
        var rst = session.Port<W1>("rst");
        var en = session.Port<W1>("en");
        var count = session.Port<W8>("count");

        int risingCount = 0;
        using var sub = session.OnRisingEdge(clk, _ => risingCount++);

        rst.Write(new UInt<W1>(1));
        session.TickClock(clk);
        rst.Write(new UInt<W1>(0));
        en.Write(new UInt<W1>(1));
        session.RunCycles(clk, 5);
        Assert.Equal(5UL, (ulong)count.ReadUInt().Value);
        Assert.Equal(6, risingCount);

        // Force / release test.
        count.Force(new UInt<W8>(0xAA));
        Assert.Equal(0xAAUL, (ulong)count.ReadUInt().Value);
        count.Release();
        Assert.Equal(5UL, (ulong)count.ReadUInt().Value);

        // Native checkpoint fork & restore via StateCheckpointManager!
        var mgr = session.CreateCheckpointManager();
        Assert.True(mgr.IsSupported);
        using (var ckpt = mgr.Save("after-5-cycles"))
        {
            var outcomes = await mgr.RunForkedAsync(ckpt,
            [
                ("branch-10-cycles", () =>
                {
                    session.RunCycles(clk, 10);
                    return Task.FromResult((ulong)count.ReadUInt().Value);
                }),
                ("branch-3-cycles", () =>
                {
                    session.RunCycles(clk, 3);
                    return Task.FromResult((ulong)count.ReadUInt().Value);
                })
            ]);

            Assert.Equal(2, outcomes.Count);
            Assert.True(outcomes[0].Succeeded);
            Assert.Equal(15UL, outcomes[0].Result);
            Assert.True(outcomes[1].Succeeded);
            Assert.Equal(8UL, outcomes[1].Result);
            Assert.Equal(5UL, (ulong)count.ReadUInt().Value); // restored cleanly after all branches!
        }

        // Parallel multi-core isolated direct simulation (4 workers concurrently).
        var results = await DirectSimSession.RunParallelAsync(
            4,
            _ => new MockVeloSimCounterModel(),
            (workerId, s, _) =>
            {
                var c = s.Port<W1>("clk");
                var e = s.Port<W1>("en");
                var q = s.Port<W8>("count");
                e.Write(new UInt<W1>(1));
                s.RunCycles(c, 10 + workerId * 5);
                return (ulong)q.ReadUInt().Value;
            },
            ct);

        Assert.Equal([10UL, 15UL, 20UL, 25UL], results);
    }

    readonly struct W4 : IWidth { public static int Bits => 4; }

    [Fact]
    public async Task Axi4FullSupportsIncrWrapNarrowStrobesAndProtocolChecking()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        var clk = new VirtualProtocolClock();
        var bus = new Axi4Bus<W4, W32, W32, W4>
        {
            Clock = clk,
            AwId = new VirtualVectorPin<W4>(clk),
            AwAddr = new VirtualVectorPin<W32>(clk),
            AwLen = new VirtualVectorPin<W8>(clk),
            AwSize = new VirtualVectorPin<Axi4SizeWidth>(clk),
            AwBurst = new VirtualVectorPin<Axi4BurstWidth>(clk),
            AwValid = new VirtualBitPin(clk),
            AwReady = new VirtualBitPin(clk),
            WData = new VirtualVectorPin<W32>(clk),
            WStrb = new VirtualVectorPin<W4>(clk),
            WLast = new VirtualBitPin(clk),
            WValid = new VirtualBitPin(clk),
            WReady = new VirtualBitPin(clk),
            BId = new VirtualVectorPin<W4>(clk),
            BResp = new VirtualVectorPin<AxiRespWidth>(clk),
            BValid = new VirtualBitPin(clk),
            BReady = new VirtualBitPin(clk),
            ArId = new VirtualVectorPin<W4>(clk),
            ArAddr = new VirtualVectorPin<W32>(clk),
            ArLen = new VirtualVectorPin<W8>(clk),
            ArSize = new VirtualVectorPin<Axi4SizeWidth>(clk),
            ArBurst = new VirtualVectorPin<Axi4BurstWidth>(clk),
            ArValid = new VirtualBitPin(clk),
            ArReady = new VirtualBitPin(clk),
            RId = new VirtualVectorPin<W4>(clk),
            RData = new VirtualVectorPin<W32>(clk),
            RResp = new VirtualVectorPin<AxiRespWidth>(clk),
            RLast = new VirtualBitPin(clk),
            RValid = new VirtualBitPin(clk),
            RReady = new VirtualBitPin(clk)
        };

        var checker = new Axi4ProtocolChecker();
        var master = new Axi4Master<W4, W32, W32, W4>(bus, checker);
        var slave = new Axi4SlaveMemory<W4, W32, W32, W4>(bus, checker);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var slaveTask = slave.ServeAsync(cts.Token);

        async Task<T> RunWithClock<T>(Task<T> op)
        {
            for (int i = 0; i < 200 && !op.IsCompleted; i++)
            {
                clk.Tick();
                await Task.Yield();
            }
            return await op;
        }

        // 1. 4-beat INCR write with narrow byte strobe on beat 1 (only bytes 0 & 2 written).
        var wr = await RunWithClock(master.WriteBurstAsync(
            new Axi4WriteRequest(
                Id: 0x5,
                Address: 0x100,
                Beats: [0x11223344UL, 0xAABBCCDDUL, 0x55667788UL, 0xDEADBEEFUL],
                Strobes: [0xFUL, 0x5UL, 0xFUL, 0xFUL],
                Burst: Axi4BurstType.Incr),
            cts.Token));
        Assert.Equal(0x5UL, wr.Id);
        Assert.Equal(AxiResponse.Okay, wr.Response);

        // 2. 4-beat WRAP read starting at 0x108 (wraps 0x108 -> 0x10C -> 0x100 -> 0x104!).
        var rd = await RunWithClock(master.ReadBurstAsync(
            new Axi4ReadRequest(Id: 0x9, Address: 0x108, BeatCount: 4, Burst: Axi4BurstType.Wrap),
            cts.Token));
        Assert.Equal(0x9UL, rd.Id);
        Assert.Equal(4, rd.Beats.Count);
        Assert.Equal(0x55667788UL, rd.Beats[0]); // 0x108
        Assert.Equal(0xDEADBEEFUL, rd.Beats[1]); // 0x10C
        Assert.Equal(0x11223344UL, rd.Beats[2]); // 0x100 (wrapped!)
        Assert.Equal(0x00BB00DDUL, rd.Beats[3]); // 0x104 (narrow strobe 0b0101 preserved bytes 0 & 2!)

        checker.ThrowIfViolated();
        cts.Cancel();
        try { await slaveTask; } catch (OperationCanceledException) { }

        // 3. Protocol checker must detect 4KB boundary crossing & illegal WRAP length.
        var badChecker = new Axi4ProtocolChecker();
        badChecker.CheckAddressPhase("AW", 0xFF8, 4, 2, Axi4BurstType.Incr, 4); // crosses 0x1000!
        badChecker.CheckAddressPhase("AR", 0x100, 3, 2, Axi4BurstType.Wrap, 4); // length 3 illegal for WRAP!
        Assert.Contains(badChecker.Violations, v => v.Rule == "AXI4-4KB");
        Assert.Contains(badChecker.Violations, v => v.Rule == "AXI4-WRAP-LEN");
        Assert.Throws<InvalidOperationException>(() => badChecker.ThrowIfViolated());
    }

    [Fact]
    public void RelationalConstraintSolverSolvesAxiBoundaryAlignmentWeightsAndDetectsUnsat()
    {
        var model = new ConstraintModel();
        var offset = model.AddVar("offset", 12, 0, 4095);
        var bytes = model.AddVar("bytes", 12, 4, 256);
        var burst = model.AddVar("burst", 2, 0, 2); // 0=FIXED, 1=INCR, 2=WRAP
        var id0 = model.AddVar("id0", 4);
        var id1 = model.AddVar("id1", 4);

        model.AddAligned(offset, 4)
             .AddInSet(bytes, 4, 8, 16, 32, 64)
             .AddSumLessOrEqual(offset, bytes, 4096)
             .AddAllDifferent(id0, id1)
             .AddImplication("WRAP requires bytes <= 64 and offset % bytes == 0",
                 [burst, offset, bytes],
                 a => a[0] == 2,
                 a => a[2] <= 64 && (a[1] % a[2]) == 0)
             .AddWeight(offset, 0, 255, 10)
             .AddSoftConstraint(5, [burst], a => a[0] == 1);

        var solutionsA = model.SolveMany(new Random(2026), 25);
        var solutionsB = model.SolveMany(new Random(2026), 25);
        Assert.Equal(25, solutionsA.Count);

        for (int i = 0; i < solutionsA.Count; i++)
        {
            var s = solutionsA[i];
            Assert.Equal(s[offset], solutionsB[i][offset]); // deterministic replay
            Assert.Equal(0UL, s[offset] & 3UL);
            Assert.True(s[offset] + s[bytes] <= 4096UL);
            Assert.NotEqual(s[id0], s[id1]);
            if (s[burst] == 2) Assert.Equal(0UL, s[offset] % s[bytes]);
        }

        // Contradictory model must throw UnsatisfiableConstraintException.
        var unsat = new ConstraintModel();
        var x = unsat.AddVar("x", 8, 100, 200);
        var y = unsat.AddVar("y", 8, 100, 200);
        unsat.AddSumLessOrEqual(x, y, 150);
        Assert.Throws<UnsatisfiableConstraintException>(() => unsat.Solve(new Random(1)));
    }
}
