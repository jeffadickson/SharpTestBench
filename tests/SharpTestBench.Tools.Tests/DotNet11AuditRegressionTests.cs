using System.Collections.Concurrent;
using SharpTestBench.Tools;
using Xunit;

public sealed class DotNet11AuditRegressionTests
{
    sealed class SingleThreadSynchronizationContext : SynchronizationContext
    {
        readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = new();
        public int PostCount;
        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref PostCount);
            queue.Add((d, state));
        }
        public override void Send(SendOrPostCallback d, object? state) => d(state);
    }

    [Fact]
    public void BoundedCaptureDoesNotDeadlockOnBlockedSynchronizationContext()
    {
        var previous = SynchronizationContext.Current;
        var context = new SingleThreadSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var result = new CommandRunner().Run(["dotnet", "--version"], Environment.CurrentDirectory, capture: true, check: true, timeout: TimeSpan.FromSeconds(15));
            Assert.Equal(0, result.ExitCode);
            Assert.False(string.IsNullOrWhiteSpace(result.Output));
            Assert.Equal(0, Volatile.Read(ref context.PostCount));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public void InputEvidenceCapturesSiblingRuntimeConfigDevJson()
    {
        var temp = Path.Combine(Path.GetTempPath(), "stb-devcfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var source = Path.Combine(temp, "top.sv"); File.WriteAllText(source, "module top; endmodule\n");
            var assembly = Path.Combine(temp, "TestBench.dll"); File.WriteAllText(assembly, "dll");
            var runtimeConfig = Path.Combine(temp, "TestBench.runtimeconfig.json"); File.WriteAllText(runtimeConfig, "{}");
            var devConfig = Path.Combine(temp, "TestBench.runtimeconfig.dev.json"); File.WriteAllText(devConfig, "{\"runtimeOptions\":{\"configProperties\":{\"X\":1}}}");
            var deps = Path.Combine(temp, "TestBench.deps.json"); File.WriteAllText(deps, "{}");
            var host = Path.Combine(temp, "libhost.so"); File.WriteAllText(host, "host");
            var bootstrap = Path.Combine(temp, "bootstrap.vpi"); File.WriteAllText(bootstrap, "boot");
            var gpi = Path.Combine(temp, "libgpi.so"); File.WriteAllText(gpi, "gpi");
            var impl = Path.Combine(temp, "libvpi.so"); File.WriteAllText(impl, "impl");
            var hostfxr = Path.Combine(temp, "libhostfxr.so"); File.WriteAllText(hostfxr, "fxr");
            var manifest = Path.Combine(temp, "manifest.json"); File.WriteAllText(manifest, "{}");

            var config = new RunManifest(
                SchemaVersion: 1, Simulator: "icarus", Top: "top",
                Sources: [source], Assembly: assembly, NativeHost: host,
                IcarusBootstrap: bootstrap, GpiLibrary: gpi, DotnetRoot: temp,
                OutputDirectory: Path.Combine(temp, "out"), Seed: 1,
                GpiEntryPoint: "entry", GpiImpl: impl + ":vpi");

            var captured = InputEvidence.Capture(temp, manifest, config, hostfxr);
            Assert.Contains(captured, item => item.Role == "managed-config" && item.Path == Path.GetFullPath(devConfig));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void CommandRunnerStripsForceColorWhenCapturingOutput()
    {
        var script = "import os,sys; sys.stdout.write((os.environ.get('FORCE_COLOR') or 'NONE') + ':' + (os.environ.get('NO_COLOR') or 'NONE'))";
        var python = Environment.GetEnvironmentVariable("CS_PYTHON") ?? (OperatingSystem.IsWindows() ? "python" : "python3");
        var result = new CommandRunner().Run([python, "-c", script], Environment.CurrentDirectory,
            environment: new Dictionary<string, string?> { ["FORCE_COLOR"] = "1" }, capture: true, check: true, timeout: TimeSpan.FromSeconds(15));
        Assert.Equal("NONE:1", result.Output);
    }
}
