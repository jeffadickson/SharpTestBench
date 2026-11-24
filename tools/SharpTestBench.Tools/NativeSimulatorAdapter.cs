namespace SharpTestBench.Tools;

/// <summary>
/// Standalone zero-Python, zero-cocotb native simulator adapter configuration pointing
/// directly at SharpTestBench's own C++20 IEEE 1800 VPI library (<c>libsharptestbench_vpi</c>).
/// </summary>
internal sealed record NativeSimulatorAdapter(
    string Version,
    string LibsDir,
    string Bootstrap,
    string? GpiEntryPoint,
    string? Implementation)
{
    public static NativeSimulatorAdapter Inspect(ToolContext context, string simulator = "icarus")
    {
        if (!new[] { "icarus", "verilator", "ghdl", "nvc", "velosim" }.Contains(simulator, StringComparer.Ordinal))
            throw new ArgumentException("Unknown simulator: " + simulator);

        string libsDir = context.At("build");
        string vpiPath = Path.Combine(libsDir, NativeBuildCommand.VpiName);
        if (!File.Exists(vpiPath))
            vpiPath = NativeBuildCommand.BuildVpi(context, libsDir);

        return new NativeSimulatorAdapter(
            Version: "0.8.0-standalone-vpi",
            LibsDir: libsDir,
            Bootstrap: vpiPath,
            GpiEntryPoint: vpiPath + ",vlog_startup_routines",
            Implementation: vpiPath + ":vlog_startup_routines");
    }

    public (string Library, string Entry) NativeEntry()
    {
        int index = GpiEntryPoint?.LastIndexOf(',') ?? -1;
        if (GpiEntryPoint is null || index <= 0 || index == GpiEntryPoint.Length - 1)
            throw new InvalidDataException("Invalid native simulator entry point");
        return (GpiEntryPoint[..index], GpiEntryPoint[(index + 1)..]);
    }

    public (string Library, string Entry) ImplementationEntry()
    {
        int index = Implementation?.LastIndexOf(':') ?? -1;
        if (Implementation is null || index <= 0 || index == Implementation.Length - 1)
            throw new InvalidDataException("Invalid implementation entry point");
        return (Implementation[..index], Implementation[(index + 1)..]);
    }
}
