using SharpTestBench;
using SharpTestBench.TestingPlatform;

return await SharpTestBenchTestingExtensions.RunAsync(args, typeof(DirectMtpSampleSuite).Assembly);

public static class DirectMtpSampleSuite
{
    sealed class InlineVeloSimAccumulator : IDirectSimModel
    {
        static readonly IReadOnlyList<DirectSignalInfo> Sigs =
        [
            new(0, "clk", 1, DirectPortDirection.Input),
            new(1, "addend", 8, DirectPortDirection.Input),
            new(2, "acc", 16, DirectPortDirection.Output)
        ];

        readonly DirectWord64[] state =
        [
            DirectWord64.FromUInt64(0, 1),
            DirectWord64.FromUInt64(0, 8),
            DirectWord64.FromUInt64(0, 16)
        ];
        bool prevClk;

        public string BackendName => "velosim-direct";
        public string ModelName => "acc16";
        public IReadOnlyList<DirectSignalInfo> Signals => Sigs;
        public ulong Time { get; private set; }
        public bool GotFinish => false;
        public void TimeInc(ulong delta) => Time += delta;
        public void Final() { }
        public int SignalByName(string name) => name switch { "clk" => 0, "addend" => 1, "acc" => 2, _ => -1 };
        public DirectWord64 GetSignal(int id) => state[id];
        public void PutSignal(int id, DirectWord64 value) => state[id] = value;

        public void Eval()
        {
            bool clk = (state[0].Value & 1UL) != 0;
            if (!prevClk && clk)
                state[2] = DirectWord64.FromUInt64((state[2].Value + state[1].Value) & 0xFFFFUL, 16);
            prevClk = clk;
        }
    }

    [DirectSimTest(Backend = "velosim-direct", Seed = 42)]
    public static void AccumulatorMatchesGoldenSum(DirectSimTestContext ctx)
    {
        using var session = ctx.OpenSession(new InlineVeloSimAccumulator());
        var clk = session.Port<W1>("clk");
        var addend = session.Port<W8>("addend");
        var acc = session.Port<W16>("acc");

        ulong expected = 0;
        for (int i = 0; i < 20; i++)
        {
            ulong v = (ulong)ctx.Random.Next(0, 256);
            addend.Write(new UInt<W8>(v));
            session.TickClock(clk);
            expected = (expected + v) & 0xFFFFUL;
            if ((ulong)acc.ReadUInt().Value != expected)
                throw new InvalidOperationException($"Mismatch at step {i}: expected {expected}, got {acc.ReadUInt().Value}.");
        }
    }

    [DirectSimTest(Backend = "verilator-direct", Seed = 99)]
    public static Task ConstraintSolverProducesValidAlignedBurst(DirectSimTestContext ctx)
    {
        var model = new ConstraintModel();
        var addr = model.AddVar("addr", 12, 0, 4095);
        var len = model.AddVar("len", 8, 4, 64);
        model.AddAligned(addr, 4).AddSumLessOrEqual(addr, len, 4096);
        var sol = model.Solve(ctx.Random);
        if ((sol[addr] & 3UL) != 0 || sol[addr] + sol[len] > 4096UL)
            throw new InvalidOperationException("Constraint solution violated invariants.");
        return Task.CompletedTask;
    }

    [DirectSimTest(Skip = "Demonstrates MTP skipped test node state")]
    public static void SkippedDemoTest() { }
}
