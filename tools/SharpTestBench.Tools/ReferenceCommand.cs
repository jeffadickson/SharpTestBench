using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace SharpTestBench.Tools;

/// <summary>
/// Report validation and structured trace comparison helpers. External Python/cocotb
/// oracle execution has been removed; SharpTestBench runs purely natively without Python.
/// </summary>
internal static class ReferenceCommand
{
    static void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }

    public static void ValidateReport(string path, bool exactlyOne)
    {
        var document = XDocument.Load(path); var count = document.Descendants("testcase").Count();
        Require(count > 0 && (!exactlyOne || count == 1) && !document.Descendants("failure").Any() && !document.Descendants("error").Any(), "Test report failed or reported no tests");
    }

    public static void Workload(ToolContext context, string kind, string work, string? python = null)
    {
        _ = (context, kind, work, python);
        throw new NotSupportedException("Python/cocotb oracle execution has been eliminated. Use SharpTestBench native workloads (`axi-workload`, `dsp-workload`, `cpu-workload`) or `direct-benchmark`.");
    }

    public static void CompareStructured(JsonElement actual, JsonElement expected)
    {
        var differences = new Dictionary<string, (JsonElement Managed, JsonElement Reference)>
        {
            ["selection"] = (JsonSerializer.SerializeToElement(new[] { 0, 11, 5, 1 }), JsonSerializer.SerializeToElement(new[] { 0, 11, 2, 0 })),
            ["failure_after_cleanup"] = (JsonSerializer.SerializeToElement(5), JsonSerializer.SerializeToElement(2)),
            ["parent_cleanup"] = (JsonSerializer.SerializeToElement(4), JsonSerializer.SerializeToElement(2)),
            ["cleanup_failure"] = (JsonSerializer.SerializeToElement("propagated"), JsonSerializer.SerializeToElement("ignored"))
        };
        foreach (var pair in differences) Require(actual.TryGetProperty(pair.Key, out var left) && expected.TryGetProperty(pair.Key, out var right) && JsonElement.DeepEquals(left, pair.Value.Managed) && JsonElement.DeepEquals(right, pair.Value.Reference), "Changed cancellation contract: " + pair.Key);
        var a = JsonNode.Parse(actual.GetRawText())!.AsObject(); var b = JsonNode.Parse(expected.GetRawText())!.AsObject(); foreach (var name in differences.Keys) { a.Remove(name); b.Remove(name); }
        Require(JsonNode.DeepEquals(a, b), "Structured trace mismatch");
    }

    public static void Execute(ToolContext context, string command, string[] arguments)
    {
        _ = (context, arguments);
        throw new NotSupportedException($"Python/cocotb reference command '{command}' has been eliminated. SharpTestBench now uses standalone native VPI/Direct backends and `diff-sim` without Python or cocotb.");
    }
}
