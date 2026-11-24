# Contributing to SharpTestBench

Start with [README](README.md), the [documentation index](docs/README.md), and
[tracked tasks](docs/TASKS_INDEX.md). Choose an issue before expanding scope.

## Repository layout

| Directory | Purpose |
|---|---|
| src/SharpTestBench | Managed types, scheduling, handles, direct simulation, fuzzing, and test runner |
| src/SharpTestBench.Protocols | Generic-math protocol VIPs (AXI4, AXI-Stream, AXI4-Lite, APB, Wishbone, SPI/UART/I2C, TileLink-UL, Ethernet, UVM-lite) |
| src/SharpTestBench.Generators | Roslyn incremental source generators (RTL ports, registers, packed structs) |
| src/SharpTestBench.TestingPlatform | Native `Microsoft.Testing.Platform` (`dotnet test`) adapter |
| native | Standalone C++20 IEEE 1800 VPI backend (`stb_vpi.cpp`), CoreCLR host, versioned C ABI, and Direct Verilator/VeloSim headers |
| tests/SharpTestBench.Tests | Simulator-independent unit and flagship feature tests |
| tests/Integration | SystemVerilog integration fixtures |
| tests/VhdlIntegration | VHDL integration fixtures |
| tests/Benchmark | Matched microbenchmarks |
| tools | Pure-C# build, packaging, compiler checks, FST/VCD tools, and diagnostic runners |
| docs | Design notes, StrictDoc requirements, migration guides, and historical evidence |

Open SharpTestBench.slnx with a .NET 11-capable IDE (`global.json` pins SDK `11.0.100`; install the .NET 10 runtime alongside it for `net10.0` helper/test projects). Run `dotnet build
SharpTestBench.slnx -c Release` and `dotnet run --project tests/SharpTestBench.Tests
-c Release`. Native tests require a C++20 compiler and the simulator dependencies in README (no Python or cocotb required).

## Change and review rules

Before every commit, update the root [prompt.md](prompt.md) with the current work, actual validation, remaining tasks and delivery state. Include it in the same commit so another chat or VS Code session can resume without earlier conversation history. Read it before starting work; preserve historical evidence as historical.

Exception: the [endurance results publisher](docs/ENDURANCE.md) creates data-only
result commits containing exactly its allowlisted JSON summary and checksums.
Those automated result commits must not contain a source-tree continuation prompt.


Use a focused branch and reference the relevant issue. Include the problem,
behavior change and actual validation results in the PR. Keep generated build
output out of git; retain intentional evidence snapshots under docs/evidence.
Never store credentials, private DUT files or license material in test artifacts.

Simulator calls require the simulator thread. Do not block it waiting for an
unfinished task. Test cancellation, phase rules, unknown values and native ABI
failures when changes affect them. Preserve upstream notices and pin provenance.

Close an issue only when its completion criteria are met. An unavailable backend
is not a passing feature test. Mark installation/license dependencies as blockers.
Historical benchmark figures are not evidence of current whole-project speedup.
CI currently covers Linux unit/build and Icarus; NVC, GHDL, Verilator, commercial
simulators and other OSes require separate recorded validation.
