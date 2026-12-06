# SharpTestBench — C# HDL verification, v0.8.0-alpha

A standalone, zero-Python, zero-cocotb C#/.NET 11 hardware verification framework
featuring a pure MIT standalone IEEE 1800 VPI backend (`libsharptestbench_vpi`),
zero-GPI Direct Verilator and VeloSim C++20 backends, native `dotnet test`
(`Microsoft.Testing.Platform`) execution, and compile-time RTL port generation.
See [INNOVATIONS.md](docs/INNOVATIONS.md) for flagship capabilities,
[MIGRATING_FROM_COCOTB.md](docs/MIGRATING_FROM_COCOTB.md) for side-by-side migration,
and `docs/OPEN_WORK.md` for remaining work.

Version 0.7 adds [HDL discovery and automatic packed layouts](docs/DISCOVERY.md).
Verilator now supplies actual multidimensional packed ranges and package members;
other backends expose a checked bit-range fallback with explicit availability.

Formerly **CocotbSharp**. Version 0.8 renames the public package and namespace,
adds portable named packed-struct views and cycle-boundary clock updates.
See [migration and examples](docs/MIGRATION_0_8.md).

## Project navigation

- [Current chat / VS Code continuation prompt](prompt.md) — update before every commit.

- [Documentation](docs/README.md)
- [Repository layout and contributing](CONTRIBUTING.md)
- [Resume development on another computer](docs/handoff/README.md)
- [Saved development history and peer reviews](docs/development-history/README.md)
- [All GitHub tasks](docs/TASKS_INDEX.md)
- Open `SharpTestBench.slnx` to build the managed projects together.

## Implemented

- Standalone C++20 IEEE 1800 VPI backend (`native/stb_vpi.cpp`) and versioned C host ABI (`native/abi.cpp`) with **zero cocotb and zero Python runtime/build dependencies**.
- Zero-GPI Direct Verilator (`native/direct/verilator_direct.hpp`) and VeloSim (`native/direct/velosim_direct.hpp`) C++20 backends with multi-core parallel execution and `direct-codegen` / `direct-benchmark` CLIs.
- Native `Microsoft.Testing.Platform` (`dotnet test`) adapter (`SharpTestBench.TestingPlatform`) and Roslyn RTL-to-C# port generator (`RtlPortGenerator`) parsing `.sv`/`.v`/`.vhd`/`.vhdl` directly.
- Compiled simulation coroutine scheduling on the simulator thread with NativeAOT direct-host and bidirectional SystemVerilog DPI-C interoperability.
- Timer, rising/falling/value-change, ReadOnly, ReadWrite, NextTimeStep, First,
  Combine, ClockCycles, and trigger timeouts.
- Cancellable native registrations; deferred deposits; ReadOnly write guards.
- Named test jobs, task-scoped cancellation, structured task groups, and task combinators.
- Background failure propagation, test timeouts, and leak checks that cannot be waived by expected exceptions.
- Manual-reset events, FIFO semaphore/lock, bounded FIFO, LIFO and priority queues with immediate TryPut/TryGet, clock driver.
  See [queue contracts](docs/QUEUES.md) for capacity, cancellation and reserved-waiter semantics.
- Checked fixed-width signed/unsigned types, four-state bit vectors, nine-state
  logic operators and immutable logic arrays, HDL range-aware value arrays.
- Strict signed/unsigned signal APIs; unavailable signedness is reported explicitly.
- Protocol VIPs (`SharpTestBench.Protocols`): AXI4/AXI3/AXI4-Lite/AXI-Stream (`AddressSpace`, pipelined masters/slaves/RAMs/monitors, `FromPrefix`), PCIe Gen1–5 (`Tlp`, Config Space, `PcieRootComplex`, `PcieSwitch`, Endpoint/DMA/MSI/MSI-X, Xilinx US+ RQ/RC/CQ/CC, Intel S10/P-Tile), Ethernet (MII, GMII, RGMII DDR/SDR, XGMII 32/64b DIC/IFG, MAC, IEEE 1588 PTP, MDIO Cl.22/45), Serial (UART 5–9b/parity/break, I2C 7/10-bit/repeated-START/clock-stretch/Memory, SPI Master/Slave, QSPI Master/Flash), SoC buses (APB3/4, Wishbone B4 pipelined, TileLink-UL/UH/C, AHB/AHB-Lite, Avalon-MM/ST), Debug/Field/Memory (JTAG IEEE 1149.1, CAN 2.0/FD, USB 2.0 UTMI, SRAM/SDRAM/DDR3-4/HyperBus), `DirectSimSession` pin adapters, and UVM-lite (`TransactionDriver`, `OutOfOrderScoreboard`, `VirtualSequencer`).
- Pure-C# GTKWave FST + VCD waveform diffing (`diff-sim`), timeline inspection (`inspect`), relational constraint solver (`ConstraintSolver`), and coverage-guided multi-core `ParallelRtlFuzzer`.
- Complete XML API documentation across all four shipped libraries with zero `CS1591` warnings.

The simulation runtime, tests, orchestration CLI, and native simulator bridges are 100% C# and C++20. Neither Python nor cocotb is required to build, package, or run SharpTestBench.

## Hardware-aware types

```csharp
var payload = ctx.Dut.Child("data").Unsigned<W8>();
payload.Write(new UInt<W8>(201));
await Triggers.ReadOnly();
UInt<W8> actual = payload.Read();
```

Writing a `UInt<W16>` or `SInt<W8>` to that API fails to compile. Constructors reject
numeric overflow. Wraparound must be explicit, e.g. `UInt<W8>.Wrap(256)` or `AddWrap`.
`Signal<W>` is the lower-level bit-pattern API and deliberately accepts signed,
unsigned, and four-state representations. Strict signedness lives in
`UnsignedSignal<W>` / `SignedSignal<W>` and is checked against elaborated metadata.

```csharp
[SimTest(TimeoutSteps = 100_000)]
public static async Task CheckTransfer(TestContext ctx)
{
    var clock = ctx.Dut.Child("clk").Signal<W1>();
    var data = ctx.Dut.Child("data").Unsigned<W8>();
    var sampled = ctx.Dut.Child("sampled").Unsigned<W8>();
    var clockJob = ctx.StartSoon(new SimClock(clock, period: 10).Run);

    await Triggers.FallingEdge(clock);
    data.Write(new UInt<W8>(42));
    await Triggers.RisingEdge(clock);
    await Triggers.ReadOnly(); // Wait for sequential HDL updates to settle.
    if (sampled.Read().Value != 42) throw new Exception("Transfer mismatch");
    clockJob.Cancel();
}
```

See `tests/Integration/Tests.cs` for complete examples, including a randomized
100-transaction stream test with backpressure. Define your own width by implementing
`IWidth`; e.g. `readonly struct W24 : IWidth { public static int Bits => 24; }`.

For Windows and macOS source setup and the counter example, see [ALPHA.md](docs/ALPHA.md).

## Build and run (Linux x86-64)

Prerequisites: .NET 11 SDK (pinned to `11.0.100` in `global.json`, plus the .NET 10 shared runtime for `net10.0` helper/test assemblies), a C++20-capable GCC/G++ or Clang toolchain with LTO, and a supported simulator (Icarus Verilog, Verilator, VeloSim, GHDL, or NVC). **No Python or cocotb installation is required.**
The native host (`libsharptestbench_host`) and standalone IEEE 1800 VPI backend (`libsharptestbench_vpi`) both compile with an optimized C++20 release profile; see [native build details](docs/NATIVE_ABI.md#c20-release-build-and-source-documentation).

```sh
dotnet build SharpTestBench.slnx -c Release -p:RestoreLockedMode=true
dotnet run --project tools/SharpTestBench.Tools -c Release --no-build -- native-build
dotnet run --project tests/SharpTestBench.Tests -c Release --no-build -- -xml build/managed-results.xml
dotnet tests/SharpTestBench.TestingPlatform.Tests/bin/Release/net10.0/SharpTestBench.TestingPlatform.Tests.dll
dotnet run --project tools/SharpTestBench.Tools -c Release --no-build -- direct-benchmark --cycles 200000 --threads 4
dotnet run --project tools/SharpTestBench.Tools -c Release --no-build -- run --sim icarus
dotnet run --project tools/SharpTestBench.Tools -c Release --no-build -- run --sim verilator
dotnet run --project tools/SharpTestBench.Tools -c Release --no-build -- run --sim ghdl
dotnet run --project tools/SharpTestBench.Tools -c Release --no-build -- run --sim nvc
dotnet run --project tools/SharpTestBench.Tools -c Release --no-build -- typecheck
```

The C# `run` helper builds a test assembly, native host, standalone VPI backend, and HDL, then checks the JSON results;
a failed test, absent results, or simulator failure gives a nonzero CLI exit.
It has a 120-second wall-clock watchdog in addition to simulation-time deadlines.
`--filter` selects test names; `--label` preserves separate reports;
`--project Benchmark` runs the matched benchmark assembly. `--no-build` skips
managed/host compilation; simulator build/elaboration is still performed.

Override tool locations with `CS_DOTNET_ROOT`, `CS_IVERILOG`, `CS_IVL_ROOT`,
`CS_VVP`, `CS_GHDL`, `CS_NVC`; use standard `VERILATOR_ROOT`/`GHDL_PREFIX` for extracted installs.
`CS_SEED` defaults to 1. Each result records the effective seed; reproduce a single
case by setting that seed and selecting that case with `--filter`.
`CS_WALL_TIMEOUT` changes the process timeout in seconds.

Generated bindings are written to `build/DutBindings.cs` and `build/VhdlBindings.cs`.
`Bindings.Generate(root, namespaceName: "MyDut")` walks scopes/records and creates
nested `HdlArray<T>` bindings. In addition, `SharpTestBench.Generators` includes
`RtlPortGenerator` to parse `.sv`/`.v`/`.vhd`/`.vhdl` `<AdditionalFiles>` at compile
time into strongly typed `<Module>Dut` handles and `DirectSimSession` binders.

## Installable package and your own tests

`dotnet run --project tools/SharpTestBench.Tools -c Release -- package` builds `build/packages/SharpTestBench.0.8.0-alpha.nupkg` and
an isolated consumer of that package. The package contains managed code, the native
host (`libsharptestbench_host`), the standalone IEEE 1800 VPI backend (`libsharptestbench_vpi`),
Direct Verilator/VeloSim C++20 headers, build settings, and the MIT license. Only the HDL
simulator binary itself needs to be installed separately — no Python or cocotb packages are needed.
The release ZIP includes the package under `packages/`.

Add the package from a local NuGet feed to a .NET 10 or .NET 11 test library. The package's
build settings copy runtime dependencies and generate runtimeconfig.json (opt out
with `SharpTestBenchCopyRuntimeAssets=false`). Use the same unmanaged Entry.Initialize
pattern shown in `tests/Integration/Tests.cs`, then:

```sh
dotnet run --project tools/SharpTestBench.Tools -c Release -- run --assembly /path/to/MyTests.dll --source /path/to/top.sv --sim icarus
```

`--source` may be repeated; `--top` selects the HDL top; `--entry-type` overrides
`Entry, MyTests`; `--host` selects a prebuilt native host instead of the local one.
With a compiled host and assembly, `--no-build` avoids SDK/native compilation.
HDL compilation still runs. No NuGet package has been published publicly.

## Semantics and limits

- Use simulation triggers, not Task.Delay, for HDL timing. External .NET task
  continuations can be queued, but no host-thread wakeup/bridge contract is provided.
- All native operations are guarded by simulator thread affinity. No callbacks
  execute HDL access on thread-pool threads.
- A deposit is deferred to ReadWrite. Its effects may require another simulator
  evaluation cycle; use ReadOnly to observe settled values. Immediate is explicit.
- Timer durations must resolve to positive integer simulator steps. Rounding is explicit.
- `Triggers.First` cancels losing trigger registrations. `SimTasks.First` returns
  the winning task and leaves losing tasks running. `SimTasks.Combine` joins all
  tasks before propagating errors; cancelling the wait leaves those tasks running.
- `SimTasks.WithTimeout` uses simulation time and leaves the supplied task running
  on timeout. Its generic overload preserves `Task<T>` results.
- `StartSoon` jobs inherit their parent's cancellation scope. Plain trigger awaits,
  ClockCycles, queue and semaphore waits use that scope automatically. Explicit
  `CancellationToken.None` opts out for bounded cleanup. Cancellation is cooperative.
- `RunGroup` owns jobs started through the supplied group. The first child failure
  cancels its siblings and the group body; scope exit cancels and joins all children.
  The caller can catch a group failure without failing the enclosing test. Ordinary
  `ctx.StartSoon` failures still fail the test. See `docs/TASKS.md` for exact rules.
- Cleanup aborts the regression if tasks/native callbacks remain active, even when
  the test declares an expected exception.
- Task.Delay/Task.Run are not replacements for simulator waits. CPU work can use
  threads, but results need explicit synchronization and native access remains forbidden.
- Verilator cannot preserve X/Z, so unknown writes are rejected. Force/release is
  enabled only for the verified Icarus contract; Verilator and NVC force/deposit
  hold behavior failed that contract, and GHDL force behavior is not established.
- NVC/VHPI exercises the broader VHDL type suite. GHDL/VPI exercises logic, ranges,
  clocks and delta cycles; unavailable type tests are explicitly skipped with reasons.
- Fixed-string NUL and Latin-1 access is verified on NVC/Linux x86-64. Dynamic
  string NUL writes need a length-aware native API and are rejected. HDL strings
  are byte strings; Unicode outside Latin-1 is rejected.
- CoreCLR hosting is implemented for Linux, macOS and Windows. Native Icarus tests
  pass on Linux x64, Windows x64 and macOS ARM64; see [platform evidence](docs/ALPHA.md). Commercial validation and mixed-language regression remain open.
- This release has no compatibility promise for its API or native ABI.

## Validation

See `docs/VALIDATION.md`, recorded logs in `docs/evidence`, and the executable tests.
The early single-coroutine prototype's performance ratios do not describe this
framework; a new matched benchmark measures the actual runtime and typed signal API.

## License

SharpTestBench is licensed under the **MIT License** (`LICENSE`). All cocotb source
archives, BSD-3-Clause third-party bundles, and Python runtime/build dependencies
have been eliminated; IEEE 1164 nine-state logic truth tables follow IEEE Std 1164
directly, and the standalone VPI bridge (`native/stb_vpi.cpp`) implements IEEE Std 1800
VPI directly in C++20.

Version 0.4 adds a [versioned native ABI](docs/NATIVE_ABI.md), startup checks,
registration-failure tests and object metadata.

Version 0.5 adds [packed four-state vector transport](docs/PACKED_TRANSPORT.md).
The focused wide-vector microbenchmark improved 22–36× versus the old C# string
path; this is not a whole-simulation speedup.

Version 0.6 adds [typed packed views and timing checks](docs/PACKED_VIEWS_AND_TIMING.md):
explicit multidimensional indexing, struct-field deposits, phase-aware write
composition, and 81 IEEE 1164 VHDL driver-resolution pairs.

HDL-indexed managed arrays: see [range and value-array contracts](docs/VALUE_ARRAYS.md) for search, slice assignment and reindexing.

Nine-state conversion: see [explicit resolution and numeric/byte contracts](docs/LOGIC_CONVERSIONS.md).

[Logic-array transforms](docs/LOGIC_TRANSFORMS.md) cover bitwise operators, immutable slice replacement and HDL-indexed search.

A realistic DSP verification example is available in [DspFir](examples/DspFir/README.md) with injected arithmetic/backpressure faults, and [CpuCore](examples/CpuCore/README.md) verifies instruction retirement and stalled memory traffic.

API documentation uses [Sphinx + Breathe for C++ and XMLdoc for C#](docs/DOCUMENTATION.md).

Native worker builds and local Make targets are described in [Native workers](docs/NATIVE_WORKERS.md). The full helper suite uses self-contained ReadyToRun; the standalone runner and DPI golden model examples support NativeAOT.
