using System.Text.Json;
namespace SharpTestBench.Tools;
internal static class PerformancePrepareCommand
{
    public static void Execute(ToolContext context, string[] arguments)
    {
        if (arguments.Length != 0) throw new ArgumentException("native-performance-prepare accepts no arguments");
        var host = NativeBuildCommand.Build(context);
        Console.WriteLine(host);
    }
}
internal static class PackedBenchmarkCommand
{
    public static double Median(IEnumerable<double> values)
    {
        var array = values.Order().ToArray(); if (array.Length == 0 || array.Any(value => !double.IsFinite(value))) throw new InvalidDataException("Invalid benchmark sample set");
        return array.Length % 2 == 0 ? array[array.Length / 2 - 1] / 2 + array[array.Length / 2] / 2 : array[array.Length / 2];
    }
    public static void Execute(ToolContext context, string[] arguments)
    {
        if (arguments.Length != 0) throw new ArgumentException("packed-benchmark accepts no arguments");
        var rows = new List<Dictionary<string, object>>(); Directory.CreateDirectory(context.At("build")); File.Delete(context.At("build/packed-benchmark.json"));
        for (int trial = 0; trial < 3; trial++)
        {
            var label = "v05-packed-bench-" + trial; var result = context.Run([.. ToolContext.Self, "run", "--project", "Benchmark", "--filter", "PackedVectorBenchmark", "--label", label, .. (trial == 0 ? Array.Empty<string>() : ["--no-build"])], environment: new Dictionary<string, string?> { ["CS_PACKED_REVERSE"] = (trial % 2).ToString(System.Globalization.CultureInfo.InvariantCulture) }, capture: true, check: false);
            File.WriteAllText(context.At("build/" + label + "-driver.log"), result.Output + result.Error); if (result.ExitCode != 0) throw new InvalidDataException("Packed benchmark process failed");
            var lines = result.Output.Split('\n').Where(line => line.StartsWith("PACKED_MEASURE ", StringComparison.Ordinal)).ToArray(); if (lines.Length != 4) throw new InvalidDataException("Expected four benchmark measurements");
            foreach (var line in lines)
            {
                using var item = StrictJson.Parse(line[15..]); var root = item.RootElement;
                rows.Add(new() { ["trial"] = trial, ["width"] = root.GetProperty("width").GetInt32(), ["mode"] = root.GetProperty("mode").GetString()!, ["seconds"] = root.GetProperty("seconds").GetDouble(), ["managedBytes"] = root.GetProperty("managedBytes").GetDouble(), ["count"] = root.GetProperty("count").GetInt32() });
            }
        }
        var summary = new List<object>();
        foreach (var width in new[] { 256, 4096 })
        {
            var times = new Dictionary<string, double>(); var allocations = new Dictionary<string, double>();
            foreach (var mode in new[] { "string", "packed" })
            {
                var samples = rows.Where(row => (int)row["width"] == width && (string)row["mode"] == mode).ToArray();
                if (samples.Length != 3 || samples.Any(row => (double)row["seconds"] <= 0 || (int)row["count"] <= 0 || (double)row["managedBytes"] < 0)) throw new InvalidDataException("Incomplete or invalid packed benchmark samples");
                times[mode] = Median(samples.Select(row => (double)row["seconds"])); allocations[mode] = Median(samples.Select(row => (double)row["managedBytes"] / (int)row["count"]));
            }
            summary.Add(new { width, medianSeconds = times, managedBytesPerRoundTrip = allocations, speedRatio = times["string"] / times["packed"] });
        }
        StrictJson.Write(context.At("build/packed-benchmark.json"), new { description = "500 immediate known-value write/read round trips; 100 warmups per mode; 3 fresh Icarus processes; alternate mode order. Native allocation excluded from managed byte counts. Not a Python or full-project benchmark.", measurements = rows, summary }); Console.WriteLine(JsonSerializer.Serialize(summary));
    }
}
