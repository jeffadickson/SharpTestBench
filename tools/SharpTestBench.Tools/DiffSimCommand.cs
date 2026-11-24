using System.Text.Json;

namespace SharpTestBench.Tools;

internal static class DiffSimCommand
{
    public static void Execute(ToolContext context, string[] arguments)
    {
        var options = new Options(arguments, "--allow-x-optimism");
        options.Only("--left", "--right", "--sims", "--project", "--filter", "--seed", "--output", "--allow-x-optimism");

        bool allowXOptimism = options.Has("--allow-x-optimism");
        string? output = options.Get("--output");
        string leftVcd;
        string rightVcd;

        if (options.Get("--sims") is string simsArg)
        {
            var sims = simsArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (sims.Length != 2) throw new ArgumentException("--sims requires exactly two comma-separated simulator names (for example icarus,verilator).");
            string project = options.Get("--project", "Integration")!;
            string seed = options.Get("--seed", "1")!;
            string? filter = options.Get("--filter");
            string work = context.At("build/diff-sim-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(work);

            string RunOne(string sim)
            {
                string vcd = Path.Combine(work, sim + ".vcd");
                var runArgs = new List<string> { "--sim", sim, "--project", project, "--label", "diff-" + sim, "--waves", vcd };
                if (!string.IsNullOrEmpty(filter)) { runArgs.Add("--filter"); runArgs.Add(filter); }
                Environment.SetEnvironmentVariable("CS_SEED", seed);
                LegacyRunCommand.Execute(context, [.. runArgs]);
                return vcd;
            }

            leftVcd = RunOne(sims[0]);
            rightVcd = RunOne(sims[1]);
        }
        else
        {
            leftVcd = Path.GetFullPath(options.Require("--left"), context.Root);
            rightVcd = Path.GetFullPath(options.Require("--right"), context.Root);
        }

        var leftWave = WaveReader.ParseFile(leftVcd);
        var rightWave = WaveReader.ParseFile(rightVcd);
        var report = VcdParser.Compare(leftVcd, leftWave, rightVcd, rightWave);

        if (output is not null)
            StrictJson.Write(Path.GetFullPath(output, context.Root), report);

        Console.WriteLine(JsonSerializer.Serialize(report));
        bool failed = report.ValueMismatchCount > 0 || (!allowXOptimism && report.XOptimismCount > 0);
        if (failed)
        {
            var first = report.FirstDivergence!;
            string kind = first.IsXOptimism ? "X-optimism mismatch" : "value mismatch";
            throw new InvalidDataException(
                $"Differential simulation diverged ({kind}) at t={first.Time} on '{first.Signal}': left={first.LeftValue}, right={first.RightValue} (total={report.TotalMismatches}, xOptimism={report.XOptimismCount}, value={report.ValueMismatchCount}).");
        }
    }
}
