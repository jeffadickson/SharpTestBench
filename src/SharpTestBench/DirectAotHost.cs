using System.Diagnostics;
using System.Globalization;

namespace SharpTestBench;

/// <summary>Explicit, reflection-free test descriptor for NativeAOT direct-hosted testbenches.</summary>
/// <param name="Name">Simple test name.</param>
/// <param name="QualifiedName">Fully qualified diagnostic name.</param>
/// <param name="Body">Async test body receiving the simulation <see cref="TestContext"/>.</param>
/// <param name="TimeoutSteps">Simulation-step deadline.</param>
/// <param name="CleanupTimeoutSteps">Simulation-step cleanup budget.</param>
/// <param name="Stage">Execution stage index.</param>
/// <param name="Skip">True to skip execution while recording a skipped result.</param>
/// <param name="ExpectedException">Optional expected exception type.</param>
public sealed record DirectAotTest(
    string Name,
    string QualifiedName,
    Func<TestContext, Task> Body,
    ulong TimeoutSteps = 100000,
    ulong CleanupTimeoutSteps = 1000,
    int Stage = 0,
    bool Skip = false,
    Type? ExpectedException = null);

/// <summary>Reflection-free regression host enabling NativeAOT test assemblies to export
/// <c>sharptestbench_initialize</c> directly without <c>hostfxr</c> or CoreCLR hosting.</summary>
public static class DirectAotHost
{
    /// <summary>Execute an explicit list of AOT-registered tests directly inside the simulator process.</summary>
    /// <param name="suiteName">Suite identifier used in diagnostics and report metadata.</param>
    /// <param name="tests">Explicit test descriptors (no runtime reflection required).</param>
    /// <returns>0 when initialization succeeds; nonzero on fatal ABI or bootstrap error.</returns>
    public static int Initialize(string suiteName, IReadOnlyList<DirectAotTest> tests)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(suiteName);
        ArgumentNullException.ThrowIfNull(tests);
        try
        {
            Native.VerifyAbi();
            var runtime = new SimRuntime();
            runtime.Register(CallbackKind.Start, () => _ = RunSuiteAsync(runtime, suiteName, tests));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"SharpTestBench NativeAOT host failure ({suiteName}): {ex}");
            return 1;
        }
    }

    /// <summary>Filter and seed an explicit AOT test list deterministically using standard <c>CS_*</c> environment variables.</summary>
    /// <param name="tests">Declared AOT tests.</param>
    /// <param name="baseSeed">Base regression seed.</param>
    /// <param name="filter">Optional substring filter.</param>
    /// <returns>Ordered list of selected tests paired with deterministic per-test seeds.</returns>
    public static IReadOnlyList<(DirectAotTest Test, ulong Seed)> Plan(
        IReadOnlyList<DirectAotTest> tests,
        ulong baseSeed = 1,
        string? filter = null)
    {
        ArgumentNullException.ThrowIfNull(tests);
        var planned = new List<(DirectAotTest, ulong)>();
        ulong index = 0;
        foreach (var test in tests.OrderBy(t => t.Stage).ThenBy(t => t.QualifiedName, StringComparer.Ordinal))
        {
            ulong seed = unchecked(baseSeed ^ (0x9E3779B97F4A7C15UL * (++index)));
            if (filter is null || test.Name.Contains(filter, StringComparison.Ordinal) || test.QualifiedName.Contains(filter, StringComparison.Ordinal))
                planned.Add((test, seed));
        }
        return planned;
    }

    static async Task RunSuiteAsync(SimRuntime runtime, string suiteName, IReadOnlyList<DirectAotTest> tests)
    {
        string resultPath = Environment.GetEnvironmentVariable("CS_RESULTS") ?? "results.json";
        string? filter = Environment.GetEnvironmentVariable("CS_TEST_FILTER");
        ulong seed = ulong.Parse(Environment.GetEnvironmentVariable("CS_SEED") ?? "1", CultureInfo.InvariantCulture);
        var planned = Plan(tests, seed, filter);
        var results = new List<TestResult>(planned.Count);
        foreach (var (test, testSeed) in planned)
        {
            var watch = Stopwatch.StartNew();
            ulong startStep = runtime.Now;
            if (test.Skip)
            {
                results.Add(new(test.Name, "skipped", testSeed, startStep, startStep, 0, "Skipped") { QualifiedName = test.QualifiedName, Stage = test.Stage });
                continue;
            }
            var ctx = new TestContext(runtime, testSeed, test.QualifiedName, test.Stage);
            string status = "passed";
            string? error = null;
            try
            {
                await test.Body(ctx);
                if (test.ExpectedException is not null)
                {
                    status = "failed";
                    error = $"Expected exception {test.ExpectedException.Name} was not thrown.";
                }
            }
            catch (Exception ex) when (test.ExpectedException is not null && test.ExpectedException.IsInstanceOfType(ex))
            {
                status = "passed";
            }
            catch (Exception ex)
            {
                status = "failed";
                error = ex.ToString();
            }
            finally
            {
                await ctx.Cleanup.CloseAsync(CancellationToken.None);
            }
            ulong endStep = runtime.Now;
            results.Add(new(test.Name, status, testSeed, startStep, endStep, watch.Elapsed.TotalSeconds, error) { QualifiedName = test.QualifiedName, Stage = test.Stage });
        }

        var json = System.Text.Json.JsonSerializer.Serialize(results, DirectAotJsonContext.Default.ListTestResult);
        File.WriteAllText(resultPath, json);
        JunitReport.Create(results).Save(Path.ChangeExtension(resultPath, ".xml"));
        Console.WriteLine($"SharpTestBench NativeAOT ({suiteName}): {results.Count} tests; {results.Count(r => r.Status == "failed")} failed.");
        runtime.Finish();
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(List<TestResult>))]
internal sealed partial class DirectAotJsonContext : System.Text.Json.Serialization.JsonSerializerContext
{
}
