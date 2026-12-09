using System.Runtime.InteropServices;

namespace SharpTestBench.Tools;

/// <summary>
/// Exports VeloSim RTL IR (<c>velosim.rtl.v1</c>) to C++20 via VeloSim's <c>rtl-export</c> CLI and compiles
/// either a standalone VPI simulator executable (<c>&lt;top&gt;</c> linked with <c>native/stb_vpi.cpp</c>)
/// or a zero-GPI DirectSim shared library exporting <c>vs_direct_*</c>.
/// </summary>
internal static class VeloSimBuildCommand
{
    public static string FindVeloSimRoot(ToolContext context)
    {
        string? env = Environment.GetEnvironmentVariable("VELOSIM_ROOT");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(Path.Combine(env, "native/rtl/external_model.h")))
            return Path.GetFullPath(env);

        for (var dir = new DirectoryInfo(context.Root); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "VeloSim");
            if (File.Exists(Path.Combine(candidate, "native/rtl/external_model.h")))
                return candidate;
        }
        throw new DirectoryNotFoundException("Could not locate VeloSim checkout (set VELOSIM_ROOT or place VeloSim beside SharpTestBench).");
    }

    public static string ResolveRtlIrPath(ToolContext context, string[] sources)
    {
        foreach (string s in sources)
        {
            if (s.EndsWith(".rtl.json", StringComparison.OrdinalIgnoreCase) && File.Exists(s))
                return Path.GetFullPath(s);
        }
        foreach (string s in sources)
        {
            string full = Path.GetFullPath(s);
            string sidecar = Path.ChangeExtension(full, ".rtl.json");
            if (File.Exists(sidecar))
                return sidecar;
            string? dir = Path.GetDirectoryName(full);
            string stem = Path.GetFileNameWithoutExtension(full);
            if (dir is not null)
            {
                string fixture = Path.Combine(context.Root, "tests/Fixtures/protocols", stem + ".rtl.json");
                if (File.Exists(fixture)) return fixture;
            }
        }
        throw new FileNotFoundException(
            $"No VeloSim .rtl.json IR found for sources [{string.Join(", ", sources)}]. Pass a *.rtl.json source or sidecar.");
    }

    static string EnsureVeloSimToolsDll(ToolContext context, string veloSimRoot)
    {
        string dll = Path.Combine(veloSimRoot, "src/VeloSim.Tools/bin/Release/net11.0/VeloSim.Tools.dll");
        if (!File.Exists(dll))
        {
            string proj = Path.Combine(veloSimRoot, "src/VeloSim.Tools/VeloSim.Tools.csproj");
            context.Run([Path.Combine(NativeBuildCommand.SdkRoot(), OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"), "build", proj, "-c", "Release", "--nologo"]);
        }
        return dll;
    }

    static void RecreateEmptyDirectory(string dir)
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
    }

    public static string? FindVeloSimCc(ToolContext context)
    {
        string? env = Environment.GetEnvironmentVariable("VELOSIM_CC");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return Path.GetFullPath(env);

        string exe = OperatingSystem.IsWindows() ? "velosim_cc.exe" : "velosim_cc";
        try
        {
            string root = FindVeloSimRoot(context);
            foreach (string rel in new[]
            {
                Path.Combine("artifacts", "win-x64", "bin", exe),
                Path.Combine("artifacts", "native-win", "bin", exe),
                Path.Combine("build", "bin", exe),
                Path.Combine("build", exe),
            })
            {
                string p = Path.Combine(root, rel);
                if (File.Exists(p)) return p;
            }
        }
        catch (DirectoryNotFoundException) { }

        string? pathVar = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathVar))
        {
            foreach (string dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string p = Path.Combine(dir.Trim(), exe);
                if (File.Exists(p)) return p;
            }
        }
        return null;
    }

    public static string Build(ToolContext context, string[] sources, string top, string directory)
    {
        bool explicitIr = sources.Any(s => s.EndsWith(".rtl.json", StringComparison.OrdinalIgnoreCase));
        if (!explicitIr && FindVeloSimCc(context) is string velosimCc)
        {
            Directory.CreateDirectory(directory);
            string exeNameCc = OperatingSystem.IsWindows() ? top + ".exe" : top;
            string executableCc = Path.Combine(directory, exeNameCc);
            List<string> args = [velosimCc, "--sharptestbench", "--top", top, "-Mdir", Path.GetFullPath(directory), "-o", Path.GetFullPath(executableCc)];
            foreach (string s in sources) args.Add(Path.GetFullPath(s));
            context.Run(args.ToArray());

            StrictJson.Write(Path.Combine(directory, "model-build.json"), new
            {
                architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                platform = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "Darwin" : "Linux",
                simulator = "velosim-cc",
                top,
                sources = sources.Select(Path.GetFullPath).ToArray(),
                executable_sha256 = CiCommands.Hash(executableCc),
                cocotb_python = false
            });
            return executableCc;
        }

        string veloSimRoot = FindVeloSimRoot(context);
        string irPath = ResolveRtlIrPath(context, sources);
        string veloToolsDll = EnsureVeloSimToolsDll(context, veloSimRoot);

        Directory.CreateDirectory(directory);
        string sdkDir = Path.Combine(directory, "sdk");
        RecreateEmptyDirectory(sdkDir);

        string dotnet = Path.Combine(NativeBuildCommand.SdkRoot(), OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        context.Run([dotnet, veloToolsDll, "rtl-export", Path.GetFullPath(irPath), "--top", top, "--output-dir", Path.GetFullPath(sdkDir)], directory: veloSimRoot);

        string mainCpp = Path.Combine(directory, "stb_velosim_main.cpp");
        File.WriteAllText(mainCpp, $$"""
            #include "V{{top}}.h"
            #include <cstdint>
            #include <memory>

            extern "C" void (*vlog_startup_routines[])(void);

            int main(int argc, char** argv) {
                (void)argc;
                (void)argv;
                auto model = std::make_unique<V{{top}}>();
                model->useVpi();
                for (int i = 0; vlog_startup_routines[i]; ++i) {
                    vlog_startup_routines[i]();
                }
                model->runVpi();
                model->final();
                return 0;
            }
            """);

        string compiler = Environment.GetEnvironmentVariable("CXX") ?? (OperatingSystem.IsMacOS() ? "clang++" : "g++");
        string exeName = OperatingSystem.IsWindows() ? top + ".exe" : top;
        string executable = Path.Combine(directory, exeName);

        // Compile stb_vpi.cpp separately against SharpTestBench's full IEEE 1800 vpi_user.h
        // to avoid header collisions with VeloSim's subset vpi_user.h.
        string stbVpiObj = Path.Combine(directory, "stb_vpi.o");
        string[] stbVpiFlags = OperatingSystem.IsWindows()
            ? ["-DPLI_DLLISPEC="]
            : ["-fPIC"];
        context.Run([compiler, "-std=c++20", "-O3", "-c", .. stbVpiFlags, context.At("native/stb_vpi.cpp"), "-I", context.At("native"), "-o", stbVpiObj]);

        string vpiObj = Path.Combine(directory, "velosim_vpi.o");
        context.Run([compiler, "-std=c++20", "-O3", "-c", "-DVELOSIM_VPI_BUILD", Path.Combine(sdkDir, "vpi.cpp"), "-I", sdkDir, "-o", vpiObj]);

        string[] linkFlags = OperatingSystem.IsWindows()
            ? ["-Wl,--export-all-symbols", "-static-libgcc", "-static-libstdc++", "-Wl,-Bstatic", "-lpthread", "-Wl,-Bdynamic"]
            : OperatingSystem.IsMacOS()
                ? ["-Wl,-export_dynamic"]
                : ["-rdynamic", "-ldl"];

        context.Run([compiler, "-std=c++20", "-O3", "-DVELOSIM_VPI_BUILD", mainCpp, vpiObj, stbVpiObj, "-I", sdkDir, .. linkFlags, "-o", executable]);

        StrictJson.Write(Path.Combine(directory, "model-build.json"), new
        {
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            platform = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "Darwin" : "Linux",
            simulator = "velosim-vpi",
            top,
            ir = irPath,
            executable_sha256 = CiCommands.Hash(executable),
            cocotb_python = false
        });
        return executable;
    }

    public static string BuildDirectLibrary(ToolContext context, string irPath, string top, string directory)
    {
        string veloSimRoot = FindVeloSimRoot(context);
        string veloToolsDll = EnsureVeloSimToolsDll(context, veloSimRoot);

        Directory.CreateDirectory(directory);
        string sdkDir = Path.Combine(directory, "sdk_" + top);
        RecreateEmptyDirectory(sdkDir);

        string dotnet = Path.Combine(NativeBuildCommand.SdkRoot(), OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        context.Run([dotnet, veloToolsDll, "rtl-export", Path.GetFullPath(irPath), "--top", top, "--output-dir", Path.GetFullPath(sdkDir)], directory: veloSimRoot);

        string capiHeader = Path.Combine(veloSimRoot, "native/rtl/velosim_direct_capi.h");
        string bridgeCpp = Path.Combine(directory, $"V{top}_direct.cpp");
        string escapedHeader = capiHeader.Replace("\\", "/");
        File.WriteAllText(bridgeCpp, $$"""
            #include "V{{top}}.h"
            #define VELOSIM_DIRECT_MODEL_CLASS V{{top}}
            #include "{{escapedHeader}}"
            """);

        string compiler = Environment.GetEnvironmentVariable("CXX") ?? (OperatingSystem.IsMacOS() ? "clang++" : "g++");
        string libExt = OperatingSystem.IsWindows() ? ".dll" : OperatingSystem.IsMacOS() ? ".dylib" : ".so";
        string libPath = Path.Combine(directory, $"V{top}_direct{libExt}");
        string[] sharedFlags = OperatingSystem.IsWindows()
            ? ["-shared", "-static-libgcc", "-static-libstdc++"]
            : OperatingSystem.IsMacOS()
                ? ["-dynamiclib", "-fPIC"]
                : ["-shared", "-fPIC", "-ldl"];
        string[] postLinkFlags = OperatingSystem.IsWindows()
            ? ["-Wl,-Bstatic", "-lpthread", "-Wl,-Bdynamic"]
            : [];

        context.Run([compiler, "-std=c++20", "-O3", .. sharedFlags, "-DVELOSIM_VPI_BUILD", bridgeCpp, Path.Combine(sdkDir, "vpi.cpp"), "-I", sdkDir, .. postLinkFlags, "-o", libPath]);
        return libPath;
    }
}
