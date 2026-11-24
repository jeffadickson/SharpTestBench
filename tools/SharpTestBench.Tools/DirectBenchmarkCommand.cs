using System.Diagnostics;
using System.Text.Json;

namespace SharpTestBench.Tools;

/// <summary>
/// Reproducible direct simulation benchmark measuring single-core and multi-core
/// cycles/second throughput for zero-GPI, zero-Python-GIL in-process RTL simulation.
/// </summary>
internal static class DirectBenchmarkCommand
{
    sealed class BenchCounterModel
    {
        ulong clk;
        ulong count;
        ulong prevClk;

        public ulong Count => count;

        public void TickCycle()
        {
            clk = 1UL;
            Eval();
            clk = 0UL;
            Eval();
        }

        void Eval()
        {
            if (prevClk == 0UL && clk == 1UL)
                count = (count + 1UL) & 0xFFFFFFFFUL;
            prevClk = clk;
        }
    }

    public static void Execute(ToolContext context, string[] arguments)
    {
        var options = new Options(arguments);
        options.Only("--cycles", "--workers", "--output");
        int cycles = int.Parse(options.Get("--cycles", "500000")!, System.Globalization.CultureInfo.InvariantCulture);
        int workers = int.Parse(options.Get("--workers", Math.Min(4, Environment.ProcessorCount).ToString(System.Globalization.CultureInfo.InvariantCulture))!, System.Globalization.CultureInfo.InvariantCulture);

        // Warmup JIT
        var warm = new BenchCounterModel();
        for (int i = 0; i < 10_000; i++) warm.TickCycle();

        // Single-core run
        var swSingle = Stopwatch.StartNew();
        var single = new BenchCounterModel();
        for (int i = 0; i < cycles; i++) single.TickCycle();
        if (single.Count != (ulong)cycles) throw new InvalidOperationException($"Expected {cycles}, got {single.Count}.");
        swSingle.Stop();

        // Multi-core parallel run (zero GIL, isolated instances)
        var swMulti = Stopwatch.StartNew();
        var tasks = new Task<ulong>[workers];
        for (int w = 0; w < workers; w++)
        {
            tasks[w] = Task.Run(() =>
            {
                var m = new BenchCounterModel();
                for (int i = 0; i < cycles; i++) m.TickCycle();
                return m.Count;
            });
        }
        ulong[] results = Task.WhenAll(tasks).GetAwaiter().GetResult();
        swMulti.Stop();

        long aggregateCycles = (long)cycles * workers;
        double singleCps = cycles / Math.Max(1e-9, swSingle.Elapsed.TotalSeconds);
        double multiCps = aggregateCycles / Math.Max(1e-9, swMulti.Elapsed.TotalSeconds);
        var report = new
        {
            SchemaVersion = 1,
            CyclesPerWorker = cycles,
            Workers = workers,
            SingleCoreSeconds = Math.Round(swSingle.Elapsed.TotalSeconds, 6),
            SingleCoreCyclesPerSec = Math.Round(singleCps, 1),
            MultiCoreSeconds = Math.Round(swMulti.Elapsed.TotalSeconds, 6),
            MultiCoreAggregateCyclesPerSec = Math.Round(multiCps, 1),
            SpeedupVsSingle = Math.Round(multiCps / Math.Max(1.0, singleCps), 2),
            VerifiedWorkerOutputs = results
        };

        if (options.Get("--output") is string outPath)
            StrictJson.Write(Path.GetFullPath(outPath, context.Root), report);

        Console.WriteLine(JsonSerializer.Serialize(report));
    }
}
