using System.Runtime.InteropServices;

namespace SharpTestBench.Tools;

/// <summary>
/// Builds Verilator models directly via the <c>verilator</c> CLI with a generated C++20
/// VPI main harness — zero Python and zero <c>cocotb_tools</c>.
/// </summary>
internal static class VerilatorBuildCommand
{
    public static string Build(ToolContext context, string[] sources, string top, string directory, bool waves = false)
    {
        Directory.CreateDirectory(directory);
        var compiler = Environment.GetEnvironmentVariable("CXX") ?? "c++";
        var version = context.Run([compiler, "--version"], capture: true).Output;
        var vectors = version.Contains("clang", StringComparison.OrdinalIgnoreCase) ? "-fvectorize -fslp-vectorize" : "-ftree-loop-vectorize -ftree-slp-vectorize";

        string mainCpp = Path.Combine(directory, "stb_verilator_main.cpp");
        File.WriteAllText(mainCpp, $$"""
            #include "V{{top}}.h"
            #include <verilated.h>
            #include <verilated_vpi.h>
            {{(waves ? "#include <verilated_fst_c.h>\n" : "")}}
            #include <memory>

            extern "C" void (*vlog_startup_routines[])(void);

            int main(int argc, char** argv) {
                auto ctx = std::make_unique<VerilatedContext>();
                ctx->commandArgs(argc, argv);
                auto top = std::make_unique<V{{top}}>(ctx.get(), "{{top}}");
                for (int i = 0; vlog_startup_routines[i]; ++i) vlog_startup_routines[i]();
                VerilatedVpi::callCbs(cbStartOfSimulation);
                while (!ctx->gotFinish()) {
                    top->eval();
                    VerilatedVpi::callValueCbs();
                    VerilatedVpi::callCbs(cbReadWriteSynch);
                    VerilatedVpi::callCbs(cbReadOnlySynch);
                    if (!VerilatedVpi::callTimedCbs()) break;
                    ctx->timeInc(1);
                }
                VerilatedVpi::callCbs(cbEndOfSimulation);
                top->final();
                return 0;
            }
            """);

        string vpiLib = NativeBuildCommand.BuildVpi(context);
        string[] flags = ["--cc", "--exe", "--build", "--vpi", "--Wno-fatal", "--timing", "--top-module", top, "--Mdir", directory, "-o", top, "-CFLAGS", "-std=c++20 -O3 -flto " + vectors, "-LDFLAGS", "-O3 -flto " + vpiLib];
        var args = new List<string> { "verilator" };
        args.AddRange(flags);
        if (waves) args.Add("--trace-fst");
        args.AddRange(sources);
        args.Add(mainCpp);

        context.Run([.. args]);
        var executable = Path.Combine(directory, top);
        StrictJson.Write(Path.Combine(directory, "model-build.json"), new
        {
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            platform = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "Darwin" : "Linux",
            compiler = version.Split('\n')[0].TrimEnd('\r'),
            build_args = flags,
            simulator = context.Run(["verilator", "--version"], capture: true).Output.Trim(),
            waves,
            top,
            sources = sources.ToDictionary(path => path, CiCommands.Hash),
            executable_sha256 = CiCommands.Hash(executable),
            cocotb_python = false
        });
        return executable;
    }
}
