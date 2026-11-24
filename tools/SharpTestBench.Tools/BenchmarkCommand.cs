using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace SharpTestBench.Tools;
internal static class BenchmarkCommand
{
    public static Dictionary<string, double> Parse(string text)
    {
        var checksums = Regex.Matches(text, @"(?<!\S)checksum=([^\s]+)");
        if (checksums.Count != 1 || checksums[0].Groups[1].Value != "694140833") throw new InvalidDataException("Benchmark checksum differs or is ambiguous");
        var metrics = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (!line.StartsWith("MEASURE", StringComparison.Ordinal)) continue;
            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length is < 3 or > 4 || tokens[0] != "MEASURE" || tokens[1] is not ("timer" or "rw32") || tokens.Length == 4 && tokens[3] != "checksum=694140833" ||
                !double.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value) || value <= 0 || !metrics.TryAdd(tokens[1], value))
                throw new InvalidDataException("Benchmark measurement is invalid or duplicated");
        }
        if (metrics.Count != 2) throw new InvalidDataException("Benchmark measurements missing");
        return metrics;
    }
    public static void Execute(ToolContext context, string[] arguments)
    {
        if (arguments.Length != 0) throw new ArgumentException("benchmark accepts no arguments");
        var environment = new Dictionary<string, string?> { ["DOTNET_TieredCompilation"] = "0" };
        context.Run([.. ToolContext.Self, "run", "--project", "Benchmark", "--label", "benchmark-warm"], environment: environment);
        var build = context.At("build"); File.Delete(Path.Combine(build, "benchmark.json")); var records = new List<Dictionary<string, object>>();
        for (var repeat = 0; repeat < 5; repeat++)
        {
            var label = "benchmark-csharp-" + repeat;
            var result = context.Run([.. ToolContext.Self, "run", "--project", "Benchmark", "--no-build", "--label", label], environment: environment, capture: true, check: false);
            var text = File.ReadAllText(Path.Combine(build, label + "-run.log"));
            if (result.ExitCode != 0) throw new InvalidDataException("Benchmark process failed");
            var row = Parse(text).ToDictionary(pair => pair.Key, pair => (object)pair.Value); row["language"] = "csharp"; row["repeat"] = repeat; records.Add(row);
        }
        var summary = new Dictionary<string, Dictionary<string, double>>();
        foreach (var metric in new[] { "timer", "rw32" })
            summary[metric] = new Dictionary<string, double> { ["csharp"] = PackedBenchmarkCommand.Median(records.Select(sample => (double)sample[metric])) };
        StrictJson.Write(Path.Combine(build, "benchmark.json"), new { records, summary }); Console.WriteLine(JsonSerializer.Serialize(summary));
    }
}
