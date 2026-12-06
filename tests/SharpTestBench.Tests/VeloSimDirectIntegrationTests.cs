using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using SharpTestBench.Protocols;
using Xunit;

namespace SharpTestBench.Tests;

public sealed class VeloSimDirectIntegrationTests
{
    readonly struct W2 : IWidth { public static int Bits => 2; }
    readonly struct W12 : IWidth { public static int Bits => 12; }

    static readonly string CacheRoot = Path.Combine(
        Path.GetTempPath(),
        "SharpTestBench.VeloSimDirect",
        $"pid-{Environment.ProcessId}");

    static readonly ConcurrentDictionary<string, string> CompiledModels = new(StringComparer.Ordinal);
    static readonly object BuildLock = new();

    static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SharpTestBench.slnx")))
                return dir.FullName;
        }
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SharpTestBench.slnx")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate SharpTestBench.slnx.");
    }

    static string FindVeloSimRoot(string repoRoot)
    {
        string? env = Environment.GetEnvironmentVariable("VELOSIM_ROOT");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(Path.Combine(env, "native/rtl/external_model.h")))
            return Path.GetFullPath(env);

        for (var dir = new DirectoryInfo(repoRoot); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "VeloSim");
            if (File.Exists(Path.Combine(candidate, "native/rtl/external_model.h")))
                return candidate;
        }
        throw new DirectoryNotFoundException("Could not locate VeloSim checkout (set VELOSIM_ROOT or place VeloSim beside SharpTestBench).");
    }

    static string FindCompiler()
    {
        string? cxx = Environment.GetEnvironmentVariable("CXX");
        if (!string.IsNullOrWhiteSpace(cxx) && File.Exists(cxx))
            return cxx;

        if (OperatingSystem.IsWindows())
        {
            string[] candidates =
            [
                @"J:\dev\tools\msys64\ucrt64\bin\g++.exe",
                @"C:\msys64\ucrt64\bin\g++.exe",
                @"C:\mingw64\bin\g++.exe"
            ];
            foreach (string c in candidates)
            {
                if (File.Exists(c)) return c;
            }
            return "g++";
        }
        return OperatingSystem.IsMacOS() ? "clang++" : "g++";
    }

    static string FindDotnet()
    {
        string? env = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return env;
        return Process.GetCurrentProcess().MainModule?.FileName is { Length: > 0 } exe &&
               Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? exe
            : (OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
    }

    static void RunProcess(string executable, string[] args, string workingDirectory)
    {
        var psi = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (string a in args) psi.ArgumentList.Add(a);

        if (OperatingSystem.IsWindows())
        {
            string? compilerDir = Path.GetDirectoryName(executable);
            if (!string.IsNullOrEmpty(compilerDir) && Directory.Exists(compilerDir))
            {
                string currentPath = Environment.GetEnvironmentVariable("PATH") ?? "";
                psi.Environment["PATH"] = compilerDir + Path.PathSeparator + currentPath;
            }
        }

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {executable}.");
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"Command failed ({proc.ExitCode}): {executable} {string.Join(' ', args)}\n{stdout}\n{stderr}");
    }

    static string GetCompiledDirectLibrary(string irFileName, string top)
    {
        string key = $"{irFileName}|{top}";
        if (CompiledModels.TryGetValue(key, out string? existing) && File.Exists(existing))
            return existing;

        lock (BuildLock)
        {
            if (CompiledModels.TryGetValue(key, out existing) && File.Exists(existing))
                return existing;

            string repoRoot = FindRepoRoot();
            string veloSimRoot = FindVeloSimRoot(repoRoot);
            string irPath = Path.Combine(repoRoot, "tests/Fixtures/protocols", irFileName);
            string veloToolsDll = Path.Combine(veloSimRoot, "src/VeloSim.Tools/bin/Release/net11.0/VeloSim.Tools.dll");
            string dotnet = FindDotnet();

            if (!File.Exists(veloToolsDll))
            {
                RunProcess(
                    dotnet,
                    ["build", Path.Combine(veloSimRoot, "src/VeloSim.Tools/VeloSim.Tools.csproj"), "-c", "Release", "--nologo"],
                    veloSimRoot);
            }

            string workDir = Path.Combine(CacheRoot, top);
            string sdkDir = Path.Combine(workDir, "sdk");
            if (Directory.Exists(sdkDir)) Directory.Delete(sdkDir, true);
            Directory.CreateDirectory(sdkDir);

            RunProcess(dotnet, [veloToolsDll, "rtl-export", irPath, "--top", top, "--output-dir", sdkDir], veloSimRoot);

            string capiHeader = Path.Combine(veloSimRoot, "native/rtl/velosim_direct_capi.h").Replace("\\", "/");
            string bridgeCpp = Path.Combine(workDir, $"V{top}_direct.cpp");
            File.WriteAllText(bridgeCpp, $$"""
                #include "V{{top}}.h"
                #define VELOSIM_DIRECT_MODEL_CLASS V{{top}}
                #include "{{capiHeader}}"
                """);

            string ext = OperatingSystem.IsWindows() ? ".dll" : OperatingSystem.IsMacOS() ? ".dylib" : ".so";
            string libPath = Path.Combine(workDir, $"V{top}_direct{ext}");
            string compiler = FindCompiler();
            var args = new List<string> { "-std=c++20", "-O2" };
            if (OperatingSystem.IsWindows())
                args.AddRange(["-shared", "-static-libgcc", "-static-libstdc++"]);
            else if (OperatingSystem.IsMacOS())
                args.AddRange(["-dynamiclib", "-fPIC"]);
            else
                args.AddRange(["-shared", "-fPIC", "-ldl"]);
            args.AddRange(["-DVELOSIM_VPI_BUILD", bridgeCpp, Path.Combine(sdkDir, "vpi.cpp"), "-I", sdkDir]);
            if (OperatingSystem.IsWindows())
                args.AddRange(["-Wl,-Bstatic", "-lpthread", "-Wl,-Bdynamic"]);
            args.AddRange(["-o", libPath]);

            RunProcess(compiler, args.ToArray(), workDir);
            CompiledModels[key] = libPath;
            return libPath;
        }
    }

    static NativeDirectSimModel LoadModel(string irFileName, string top)
        => new(GetCompiledDirectLibrary(irFileName, top));

    [Fact]
    public async Task DirectVeloSim_AxiLiteMemory_ReadWriteStrobeAndSlvErr()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        using var model = LoadModel("axi_memory.rtl.json", "axi_memory");
        using var session = new DirectSimSession(model);
        var clk = session.Port<W1>("clk");
        var rstN = session.Port<W1>("reset_n");
        var clock = new DirectProtocolClock(session, clk);

        session.Port<W1>("stall_aw").Write(new UInt<W1>(0));
        session.Port<W1>("stall_w").Write(new UInt<W1>(0));
        session.Port<W1>("stall_ar").Write(new UInt<W1>(0));
        session.Port<W2>("fault").Write(new UInt<W2>(0));
        rstN.Write(new UInt<W1>(0));
        for (int i = 0; i < 4; i++) clock.StepCycle();
        rstN.Write(new UInt<W1>(1));
        clock.StepCycle();

        var bus = AxiLiteBus.FromPrefix(session, clock, "", reset: new DirectBitPin(session, rstN, clock), resetActiveHigh: false);
        var monitor = new AxiLiteMonitor(bus);
        using var monCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var monTask = monitor.MonitorAsync(monCts.Token);
        using var master = new AxiLitePipelinedMaster(bus);

        var wFull = await clock.RunUntilAsync(master.InitWrite(0x10, new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88 }, ct: ct), 200);
        Assert.Equal(AxiResponse.Okay, wFull.Response);

        var wSub = await clock.RunUntilAsync(master.InitWrite(0x11, new byte[] { 0xAA, 0xBB }, ct: ct), 200);
        Assert.Equal(AxiResponse.Okay, wSub.Response);

        var rd = await clock.RunUntilAsync(master.InitRead(0x10, 8, ct: ct), 200);
        Assert.Equal(AxiResponse.Okay, rd.Response);
        Assert.Equal([0x11, 0xAA, 0xBB, 0x44, 0x55, 0x66, 0x77, 0x88], rd.Data);

        var errW = await clock.RunUntilAsync(master.InitWrite(0x100, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, ct: ct), 200);
        Assert.Equal(AxiResponse.SlvErr, errW.Response);

        clock.StepCycle();
        Assert.True(monitor.ObservedTransactions.Count >= 5);
        Assert.Empty(monitor.Checker.Violations);

        monCts.Cancel();
        clock.StepCycle();
        try { await monTask; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task DirectVeloSim_AxisSkidBuffer_BackpressureAndSidebands()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        using var model = LoadModel("axis_fixture.rtl.json", "axis_mode2");
        using var session = new DirectSimSession(model);
        var clk = session.Port<W1>("clk");
        var rst = session.Port<W1>("rst");
        var clock = new DirectProtocolClock(session, clk);

        session.Port<W1>("fault").Write(new UInt<W1>(0));
        rst.Write(new UInt<W1>(1));
        for (int i = 0; i < 4; i++) clock.StepCycle();
        rst.Write(new UInt<W1>(0));
        clock.StepCycle();

        var rstPin = new DirectBitPin(session, rst, clock);
        var sBus = AxiStreamBus.FromPrefix(session, clock, "s_axis", reset: rstPin, resetActiveHigh: true);
        var mBus = AxiStreamBus.FromPrefix(session, clock, "m_axis", reset: rstPin, resetActiveHigh: true);

        using var source = new AxiStreamSource(sBus);
        using var sink = new AxiStreamSink(mBus) { Pause = PauseGenerator.Periodic(2, 1) };
        var monitor = new AxiStreamMonitor(mBus);
        using var monCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var monTask = monitor.MonitorAsync(monCts.Token);
        sink.Start();

        var f1 = new AxiStreamFrame(new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55 }, id: new BigInteger(5), dest: new BigInteger(9), user: new BigInteger(2));
        var f2 = new AxiStreamFrame(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD }, id: new BigInteger(2), dest: new BigInteger(3), user: new BigInteger(1));
        await clock.RunUntilAsync(source.SendAsync(f1, ct), 200);
        await clock.RunUntilAsync(source.SendAsync(f2, ct), 200);

        var r1 = await clock.RunUntilAsync(sink.RecvAsync(compact: true, ct: ct), 200);
        var r2 = await clock.RunUntilAsync(sink.RecvAsync(compact: true, ct: ct), 200);

        Assert.Equal(f1.Data, r1.Data);
        Assert.Equal(new BigInteger(5), r1.Id![0]);
        Assert.Equal(new BigInteger(9), r1.Dest![0]);
        Assert.Equal(new BigInteger(2), r1.User![0]);
        Assert.Equal(f2.Data, r2.Data);
        Assert.Equal(new BigInteger(2), r2.Id![0]);

        clock.StepCycle();
        Assert.True(monitor.ObservedFrames.Count >= 2);
        monCts.Cancel();
        clock.StepCycle();
        try { await monTask; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task DirectVeloSim_ApbRegBank_StrobesAndSlvErr()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        using var model = LoadModel("apb_regbank.rtl.json", "apb_regbank");
        using var session = new DirectSimSession(model);
        var clk = session.Port<W1>("clk");
        var presetn = session.Port<W1>("presetn");
        var clock = new DirectProtocolClock(session, clk);

        presetn.Write(new UInt<W1>(0));
        for (int i = 0; i < 4; i++) clock.StepCycle();
        presetn.Write(new UInt<W1>(1));
        clock.StepCycle();

        var bus = ApbBus.FromPrefix(session, clock, "", reset: new DirectBitPin(session, presetn, clock), resetActiveHigh: false);
        var monitor = new ApbMonitor(bus);
        using var monCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var monTask = monitor.MonitorAsync(monCts.Token);
        var master = new ApbWideMaster(bus);

        Assert.False(await clock.RunUntilAsync(master.WriteWordTransferAsync(0x04, new byte[] { 0x44, 0x33, 0x22, 0x11 }, 0xF, ct: ct), 100));
        Assert.False(await clock.RunUntilAsync(master.WriteWordTransferAsync(0x04, new byte[] { 0x00, 0xAA, 0x00, 0x00 }, 0x2, ct: ct), 100));
        var (rd, errR) = await clock.RunUntilAsync(master.ReadWordTransferAsync(0x04, ct: ct), 100);
        Assert.False(errR);
        Assert.Equal([0x44, 0xAA, 0x22, 0x11], rd);
        Assert.True(await clock.RunUntilAsync(master.WriteWordTransferAsync(0x40, new byte[] { 1, 2, 3, 4 }, 0xF, ct: ct), 100));

        clock.StepCycle();
        Assert.True(monitor.ObservedTransactions.Count >= 4);
        monCts.Cancel();
        clock.StepCycle();
        try { await monTask; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task DirectVeloSim_WishboneSram_PipelinedBurstsAndErr()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        using var model = LoadModel("wb_sram.rtl.json", "wb_sram");
        using var session = new DirectSimSession(model);
        var clk = session.Port<W1>("clk");
        var rst = session.Port<W1>("rst");
        var clock = new DirectProtocolClock(session, clk);

        rst.Write(new UInt<W1>(1));
        for (int i = 0; i < 4; i++) clock.StepCycle();
        rst.Write(new UInt<W1>(0));
        clock.StepCycle();

        var bus = WishboneBus.FromPrefix(session, clock, "", reset: new DirectBitPin(session, rst, clock), resetActiveHigh: true);
        var master = new WishbonePipelinedMaster(bus, pipelined: true);

        var wRes = await clock.RunUntilAsync(master.ExecuteCycleAsync(
        [
            new WishboneBeat(0x00, [0x11, 0x22, 0x33, 0x44], 0xF, true),
            new WishboneBeat(0x04, [0x55, 0x66, 0x77, 0x88], 0xF, true),
            new WishboneBeat(0x04, [0x00, 0x00, 0xEE, 0x00], 0x4, true),
        ], ct: ct), 200);
        Assert.Equal(3, wRes.Count);
        Assert.All(wRes, r => Assert.False(r.Error));

        var rRes = await clock.RunUntilAsync(master.ExecuteCycleAsync(
        [
            new WishboneBeat(0x00, null, 0xF, false),
            new WishboneBeat(0x04, null, 0xF, false),
            new WishboneBeat(0x40, null, 0xF, false),
        ], ct: ct), 200);
        Assert.Equal([0x11, 0x22, 0x33, 0x44], rRes[0].Data);
        Assert.Equal([0x55, 0x66, 0xEE, 0x88], rRes[1].Data);
        Assert.True(rRes[2].Error);
    }

    [Fact]
    public async Task DirectVeloSim_SpiEcho_Mode0FullDuplex()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        using var model = LoadModel("spi_echo.rtl.json", "spi_echo");
        using var session = new DirectSimSession(model);
        var clk = session.Port<W1>("clk");
        var rstN = session.Port<W1>("rst_n");
        var clock = new DirectProtocolClock(session, clk);

        var bus = new SpiBus
        {
            Clock = clock,
            Sclk = new DirectBitPin(session, session.Port<W1>("sclk"), clock),
            CsN = new DirectBitPin(session, session.Port<W1>("cs_n"), clock),
            Mosi = new DirectBitPin(session, session.Port<W1>("mosi"), clock),
            Miso = new DirectBitPin(session, session.Port<W1>("miso"), clock)
        };
        var master = new SpiMaster(bus, SpiMode.Mode0, lsbFirst: false);

        rstN.Write(new UInt<W1>(0));
        for (int i = 0; i < 4; i++) clock.StepCycle();
        rstN.Write(new UInt<W1>(1));
        clock.StepCycle();

        byte[] rx = await clock.RunUntilAsync(master.TransferAsync(new byte[] { 0x12, 0xAB, 0x34 }, ct), 400);
        Assert.Equal([0xA5, 0x12 ^ 0x5A, 0xAB ^ 0x5A], rx);
    }

    [Fact]
    public async Task DirectVeloSim_UartEcho_8N1RoundTrip()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        using var model = LoadModel("uart_echo.rtl.json", "uart_echo");
        using var session = new DirectSimSession(model);
        var clk = session.Port<W1>("clk");
        var rstN = session.Port<W1>("rst_n");
        var clock = new DirectProtocolClock(session, clk);
        var uart = new UartTransceiver(
            clock,
            tx: new DirectBitPin(session, session.Port<W1>("rx"), clock),
            rx: new DirectBitPin(session, session.Port<W1>("tx"), clock),
            ticksPerBit: 4);

        rstN.Write(new UInt<W1>(0));
        for (int i = 0; i < 4; i++) clock.StepCycle();
        rstN.Write(new UInt<W1>(1));
        clock.StepCycle();

        foreach (byte expected in new byte[] { 0x53, 0xA9 })
        {
            var rxTask = uart.ReceiveByteAsync(ct);
            var txTask = uart.SendByteAsync(expected, ct);
            await clock.RunUntilAsync(Task.WhenAll(txTask, rxTask), 400);
            Assert.Equal(expected, await rxTask);
        }
    }

    [Fact]
    public async Task DirectVeloSim_JtagTap_IdcodeAndCustomDr()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        using var model = LoadModel("jtag_tap.rtl.json", "jtag_tap");
        using var session = new DirectSimSession(model);
        var clk = session.Port<W1>("clk");
        var trstN = session.Port<W1>("trst_n");
        var clock = new DirectProtocolClock(session, clk);
        var bus = new JtagBus
        {
            Clock = clock,
            Tck = new DirectBitPin(session, session.Port<W1>("tck"), clock),
            Tms = new DirectBitPin(session, session.Port<W1>("tms"), clock),
            Tdi = new DirectBitPin(session, session.Port<W1>("tdi"), clock),
            Tdo = new DirectBitPin(session, session.Port<W1>("tdo"), clock),
            TrstN = new DirectBitPin(session, trstN, clock)
        };
        var master = new JtagMaster(bus);

        trstN.Write(new UInt<W1>(0));
        for (int i = 0; i < 4; i++) clock.StepCycle();
        trstN.Write(new UInt<W1>(1));
        clock.StepCycle();

        uint idcode = await clock.RunUntilAsync(master.ReadIdcodeAsync(idcodeOpcode: 1, irLength: 4, ct: ct), 600);
        Assert.Equal(0x13579BDFU, idcode);

        await clock.RunUntilAsync(master.ShiftIrAsync(2, 4, ct: ct), 300);
        BigInteger oldDr = await clock.RunUntilAsync(master.ShiftDrAsync(new BigInteger(0xBEEF), 16, ct: ct), 300);
        Assert.Equal(new BigInteger(0xCAFE), oldDr);

        BigInteger newDr = await clock.RunUntilAsync(master.ShiftDrAsync(BigInteger.Zero, 16, ct: ct), 300);
        Assert.Equal(new BigInteger(0xBEEF), newDr);
    }

    [Fact]
    public async Task DirectVeloSim_TileLinkUlMem_PutGetPartialAndDenied()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        using var model = LoadModel("tl_ul_mem.rtl.json", "tl_ul_mem");
        using var session = new DirectSimSession(model);
        var clk = session.Port<W1>("clk");
        var rst = session.Port<W1>("rst");
        var clock = new DirectProtocolClock(session, clk);

        rst.Write(new UInt<W1>(1));
        for (int i = 0; i < 4; i++) clock.StepCycle();
        rst.Write(new UInt<W1>(0));
        clock.StepCycle();

        var bus = TileLinkUHBus.FromPrefix(new DirectPinResolver(session, clock), clock, "", reset: new DirectBitPin(session, rst, clock), resetActiveHigh: true);
        var master = new TileLinkUHMaster(bus, addressSpaceSize: 256) { SourceId = 5 };

        await clock.RunUntilAsync(master.WriteAsync(0x08, new byte[] { 0x10, 0x20, 0x30, 0x40, 0x50, 0x60, 0x70, 0x80 }, ct), 200);
        await clock.RunUntilAsync(master.WriteAsync(0x09, new byte[] { 0xFF, 0xEE }, ct), 200);
        byte[] rb = await clock.RunUntilAsync(master.ReadAsync(0x08, 8, ct), 200);
        Assert.Equal([0x10, 0xFF, 0xEE, 0x40, 0x50, 0x60, 0x70, 0x80], rb);

        await Assert.ThrowsAsync<IOException>(() => clock.RunUntilAsync(master.ReadAsync(0x40, 4, ct), 200));
    }

    [Fact]
    public async Task DirectVeloSim_Axi4BurstSram_IncrWrapFixedAndStrobes()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        using var model = LoadModel("axi4_burst_sram.rtl.json", "axi4_burst_sram");
        using var session = new DirectSimSession(model);
        var clk = session.Port<W1>("clk");
        var rstN = session.Port<W1>("reset_n");
        var clock = new DirectProtocolClock(session, clk);

        rstN.Write(new UInt<W1>(0));
        for (int i = 0; i < 4; i++) clock.StepCycle();
        rstN.Write(new UInt<W1>(1));
        clock.StepCycle();

        var bus = new Axi4Bus<W4, W12, W32, W4>
        {
            Clock = clock,
            AwId = new DirectVectorPin<W4>(session.Port<W4>("awid"), clock),
            AwAddr = new DirectVectorPin<W12>(session.Port<W12>("awaddr"), clock),
            AwLen = new DirectVectorPin<W8>(session.Port<W8>("awlen"), clock),
            AwSize = new DirectVectorPin<Axi4SizeWidth>(session.Port<Axi4SizeWidth>("awsize"), clock),
            AwBurst = new DirectVectorPin<Axi4BurstWidth>(session.Port<Axi4BurstWidth>("awburst"), clock),
            AwValid = new DirectBitPin(session, session.Port<W1>("awvalid"), clock),
            AwReady = new DirectBitPin(session, session.Port<W1>("awready"), clock),
            WData = new DirectVectorPin<W32>(session.Port<W32>("wdata"), clock),
            WStrb = new DirectVectorPin<W4>(session.Port<W4>("wstrb"), clock),
            WLast = new DirectBitPin(session, session.Port<W1>("wlast"), clock),
            WValid = new DirectBitPin(session, session.Port<W1>("wvalid"), clock),
            WReady = new DirectBitPin(session, session.Port<W1>("wready"), clock),
            BId = new DirectVectorPin<W4>(session.Port<W4>("bid"), clock),
            BResp = new DirectVectorPin<AxiRespWidth>(session.Port<AxiRespWidth>("bresp"), clock),
            BValid = new DirectBitPin(session, session.Port<W1>("bvalid"), clock),
            BReady = new DirectBitPin(session, session.Port<W1>("bready"), clock),
            ArId = new DirectVectorPin<W4>(session.Port<W4>("arid"), clock),
            ArAddr = new DirectVectorPin<W12>(session.Port<W12>("araddr"), clock),
            ArLen = new DirectVectorPin<W8>(session.Port<W8>("arlen"), clock),
            ArSize = new DirectVectorPin<Axi4SizeWidth>(session.Port<Axi4SizeWidth>("arsize"), clock),
            ArBurst = new DirectVectorPin<Axi4BurstWidth>(session.Port<Axi4BurstWidth>("arburst"), clock),
            ArValid = new DirectBitPin(session, session.Port<W1>("arvalid"), clock),
            ArReady = new DirectBitPin(session, session.Port<W1>("arready"), clock),
            RId = new DirectVectorPin<W4>(session.Port<W4>("rid"), clock),
            RData = new DirectVectorPin<W32>(session.Port<W32>("rdata"), clock),
            RResp = new DirectVectorPin<AxiRespWidth>(session.Port<AxiRespWidth>("rresp"), clock),
            RLast = new DirectBitPin(session, session.Port<W1>("rlast"), clock),
            RValid = new DirectBitPin(session, session.Port<W1>("rvalid"), clock),
            RReady = new DirectBitPin(session, session.Port<W1>("rready"), clock),
        };

        var checker = new Axi4ProtocolChecker();
        var master = new Axi4Master<W4, W12, W32, W4>(bus, checker);

        var wIncr = await clock.RunUntilAsync(master.WriteBurstAsync(
            new Axi4WriteRequest(3, 0x20, [0x11111111UL, 0x22222222UL, 0x33333333UL, 0x44444444UL], SizeLog2: 2, Burst: Axi4BurstType.Incr), ct), 200);
        Assert.Equal(3UL, wIncr.Id);
        Assert.Equal(AxiResponse.Okay, wIncr.Response);

        var rIncr = await clock.RunUntilAsync(master.ReadBurstAsync(new Axi4ReadRequest(7, 0x20, 4, SizeLog2: 2, Burst: Axi4BurstType.Incr), ct), 200);
        Assert.Equal(7UL, rIncr.Id);
        Assert.Equal([0x11111111UL, 0x22222222UL, 0x33333333UL, 0x44444444UL], rIncr.Beats);

        var wWrap = await clock.RunUntilAsync(master.WriteBurstAsync(
            new Axi4WriteRequest(5, 0x48, [0xA0A0A0A0UL, 0xB1B1B1B1UL, 0xC2C2C2C2UL, 0xD3D3D3D3UL], SizeLog2: 2, Burst: Axi4BurstType.Wrap), ct), 200);
        Assert.Equal(5UL, wWrap.Id);

        var rWrap = await clock.RunUntilAsync(master.ReadBurstAsync(new Axi4ReadRequest(6, 0x40, 4, SizeLog2: 2, Burst: Axi4BurstType.Incr), ct), 200);
        Assert.Equal([0xC2C2C2C2UL, 0xD3D3D3D3UL, 0xA0A0A0A0UL, 0xB1B1B1B1UL], rWrap.Beats);

        Assert.Empty(checker.Violations);
    }

    [Fact]
    public async Task DirectVeloSim_ParallelFourWorkers_ZeroGpiIndependentModels()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;
        string dllPath = GetCompiledDirectLibrary("apb_regbank.rtl.json", "apb_regbank");

        var results = await DirectSimSession.RunParallelAsync(
            4,
            _ => new NativeDirectSimModel(dllPath),
            (workerId, session, token) =>
            {
                var clk = session.Port<W1>("clk");
                var presetn = session.Port<W1>("presetn");
                var clock = new DirectProtocolClock(session, clk);

                presetn.Write(new UInt<W1>(0));
                for (int i = 0; i < 4; i++) clock.StepCycle();
                presetn.Write(new UInt<W1>(1));
                clock.StepCycle();

                var bus = ApbBus.FromPrefix(session, clock, "", reset: new DirectBitPin(session, presetn, clock), resetActiveHigh: false);
                var master = new ApbWideMaster(bus);
                ulong addr = (ulong)((workerId + 1) * 4);
                uint pattern = 0xA500_0000U + (uint)(workerId * 0x1111U);
                byte[] bytes = BitConverter.GetBytes(pattern);

                bool wErr = clock.RunUntilAsync(master.WriteWordTransferAsync(addr, bytes, 0xF, ct: token), 100).GetAwaiter().GetResult();
                Assert.False(wErr);
                var (rd, rErr) = clock.RunUntilAsync(master.ReadWordTransferAsync(addr, ct: token), 100).GetAwaiter().GetResult();
                Assert.False(rErr);
                return BitConverter.ToUInt32(rd, 0);
            },
            ct);

        Assert.Equal([0xA500_0000U, 0xA500_1111U, 0xA500_2222U, 0xA500_3333U], results);
    }
}
