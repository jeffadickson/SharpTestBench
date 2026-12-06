# Unreleased

- Integrated **VeloSim** (`jeffadickson/VeloSim`) live VPI & zero-GPI DirectSim simulation backends and expanded live RTL protocol verification to **9 full protocol suites** across Icarus Verilog VPI, VeloSim VPI, and in-process `NativeDirectSimModel` (`STB-FLG-027`):
  - **VeloSim DirectSim C ABI & Timed VPI Scheduler (`J:\dev\VeloSim`)**: Added `native/rtl/velosim_direct_capi.h` (`vs_direct_*` C ABI), extended `native/rtl/vpi_user.h` + `external_model.h` + `vpi.cpp` (`Model::runVpi`, `cbAfterDelay`/`cbNextSimTime`/`cbReadWriteSynch`, IEEE 1800 pre-NBA `cbValueChange(clk)` + post-NBA output/RW scheduling, and `<cstring>` for GCC 16).
  - **SharpTestBench `--sim velosim` & Zero-GPI `NativeDirectSimModel`**: Added `tools/SharpTestBench.Tools/VeloSimBuildCommand.cs`, wired `--sim velosim` into `LegacyRunCommand.cs`, implemented `NativeDirectSimModel` (`src/SharpTestBench/DirectSimulation.cs`), updated `native/direct/velosim_direct.hpp`, removed `.ConfigureAwait(false)` on simulator-bound awaits (`SerialProtocols.cs`, `Axi4Full.cs`, `TileLinkAndEthernet.cs`, `UvmLite.cs`), and eliminated spurious thread hops in `DirectProtocolClock.RunUntilAsync` (`PortPins.cs`).
  - **9-Protocol Live RTL Fixtures & Verification Suites**: Added 7 new SystemVerilog DUTs + 9 matching `velosim.rtl.v1` JSON IR models (`tests/Fixtures/protocols/`), 7 new `[SimTest]` suites in `tests/ProtocolRtlIntegration/Entry.cs` (now 9 total covering AXI4-Lite, AXI4-Stream, APB4, Wishbone B4, SPI Mode 0, UART 8N1, JTAG TAP, TileLink-UL/UH, and Full AXI4), and 10 in-process `VeloSimDirectIntegrationTests` (`tests/SharpTestBench.Tests/VeloSimDirectIntegrationTests.cs`) including 4-worker parallel `DirectSimSession.RunParallelAsync`.

- Formally verified the pure algorithmic, codec, routing, address-translation, and state-machine cores of `SharpTestBench.Protocols` using **Dafny 4.11.0** and **Lean 4.36.0** (`STB-FLG-024`–`STB-FLG-026`) while preserving 100% public API compatibility and zero external NuGet dependencies (`-p:RestoreLockedMode=true`):
  - **Internal Zero-NuGet Runtime & Codegen**: Added `formal/scripts/translate_dafny.ps1` (rejecting `{:verify false}`/`assume`, verifying all 9 modules, translating to `internal` C# in `src/SharpTestBench.Protocols/Verified/VerifiedKernels.g.cs`) and MIT `src/SharpTestBench.Protocols/Verified/DafnyRuntimeShim.cs` (`ISequence<T>`, `Helpers`, `_System._ITuple2`/`Tuple2`).
  - **Milestone 1 (`STB-FLG-024`)**: Verified and wired `AddressSpaceCore.dfy` + `AddressSpace.lean` (`AddressSpace.cs` regions, `MemoryWindow` translation, ordered slice splitting, `MemoryPool` aligned/disjoint/no-double-free/`>=2^63` OOM), `JtagTapCore.dfy` + `JtagTap.lean` (16-state <= 5 `TMS=1` reset & BFS shortest paths), and `HyperBusCaCore.dfy` + `HyperBusCa.lean` (48-bit CA bijective pack/unpack with `bv_decide`).
  - **Milestone 2 (`STB-FLG-025`)**: Verified and wired `Axi4Core.dfy` + `Axi4.lean` (`Axi4Full.cs`/`AxiExtended.cs` beat addressing, power-of-2 WRAP containment, 4 KB crossing, narrow byte-strobe lanes) and `PcieCore.dfy` + `Pcie.lean` (`PcieTypes.cs`/`PcieConfigSpace.cs`/`PcieCore.cs` 3DW/4DW TLP round-trip, `ComputeByteCount`, ECRC-32, MPS/4KB payload & RCB completion splitting, Type 0/1 config routing & `SecondaryBus==0` rejection, 1 MB/4 KB bridge alignment).
  - **Milestone 3 (`STB-FLG-026`)**: Verified and wired `TileLinkCCore.dfy` + `TileLinkC.lean` (`TileLinkExtended.cs` permission lattice, SWMR safety, `GrantAck` progress), `XgmiiDicCore.dfy` + `XgmiiDic.lean` (`EthInterfaces.cs` `DIC in [0..3]` & long-run IFG >= 12), `CanCore.dfy` + `Can.lean` (CAN 2.0/FD CRC-15/17/21 and bit-stuff/de-stuff including exact trailing 5-run boundary), and `UsbCore.dfy` + `Usb.lean` (USB CRC-5/16 and 6-ones bit-stuffed NRZI round-trip).
  - **Lean 4 Axiom Audit & Differential Oracle**: Kernel-checked all 9 Lean modules + `SharpTestBenchFormal/AxiomAudit.lean` (`0 sorry`, `0` custom axioms) and added `OracleMain.lean` (`stb_oracle.exe`) + `tests/SharpTestBench.Tests/FormalDifferentialTests.cs`.
  - **Windows VPI Portability Fix**: Added `RTLD_GLOBAL` (`native/platform.h`), `-DPLI_DLLISPEC=` and `-lvpi -Wl,-u,vpip_set_callback -Wl,--export-all-symbols` (`NativeBuildCommand.cs`), and staged `CS_GPI_LIBRARY` propagation (`LegacyRunCommand.cs`) so MSYS2 Icarus Verilog VPI builds and runs cleanly on Windows.

- Expanded `SharpTestBench.Protocols` with full C# ports of `cocotbext-axi` (`AddressSpace`, `MemoryPool`, `PeripheralRegion`, `SparseMemoryRegion`, pipelined `Axi4`/`Axi3`/`AxiLite`/`AxiStream` masters/slaves/RAMs/monitors, `FromPrefix` auto-wiring, `DirectSimSession` pin adapters, `Apb`, `WishboneSlave` B4 pipelined), `cocotbext-pcie` (`Tlp`/ECRC, Config Space, `PcieRootComplex`, `PcieSwitch`, `PcieEndpoint`/DMA/P2P/MSI/MSI-X, Xilinx UltraScale+ `UltraScalePlusPcieDevice`, Intel `Stratix10PcieDevice`/`PTilePcieDevice`), `cocotbext-eth` (MII/GMII/RGMII/XGMII, `EthMac`, `PtpClock`, Clause 22/45 `MdioMaster`/`MdioSlave`), and `cocotbext-uart`/`cocotbext-i2c` + SoC/debug/memory VIPs (configurable UART 5–9b/parity/break, `I2cMaster`/`I2cDevice`/`I2cMemory`, `SpiSlave`, `QspiMaster`/`QspiFlashSlave`, `TileLinkUH`/`TileLinkC`, `Ahb*`, `AvalonMm*`/`AvalonSt*`, `JtagMaster`/`TapSlave`, `CanTransceiver` 2.0/FD, `UsbUtmiHost`/`UsbUtmiDevice`, `SramModel`/`SdramModel`/`DdrMemoryModel`, `HyperBusMaster`/`HyperBusSlave`); added `Protocol*` unit tests, live Icarus Verilog VPI integration tests (`tests/ProtocolRtlIntegration`), and StrictDoc requirements `STB-FLG-019`–`STB-FLG-023`.
- Eliminated all `cocotb` and Python runtime/build dependencies (`STB-FLG-018`): deleted `third_party/` (`cocotb-source.tar.gz`, `COCOTB-LICENSE`, `UPSTREAM.json`), `native/upstream/`, `CocotbAdapter.cs`, `PrepareUpstreamCommand.cs`, and `OracleFixturesCommand.cs`; replaced with a pure MIT standalone C++20 IEEE 1800 VPI backend (`native/stb_vpi.cpp`, `native/gpi_abi.h`, `native/vpi_user.h` -> `libsharptestbench_vpi`), pure-C# `NativeSimulatorAdapter`, and direct C++20 `verilator --cc --exe --build --vpi` builder (`VerilatorBuildCommand`); updated NuGet packaging (`SharpTestBench.csproj`, `PackageCommand.cs`) to pure `MIT` license and removed Python/cocotb steps from `.github/workflows/ci.yml` and `windows-arm64.yml`.
- Completed full XML API documentation cleanup across all 4 shipped libraries (`SharpTestBench`, `SharpTestBench.Generators`, `SharpTestBench.Protocols`, `SharpTestBench.TestingPlatform`), clearing all 445 legacy entries in `docs/api/csharp-undocumented.txt` and enforcing `CS1591` as a build error in `src/Directory.Build.props`.
- Added flagship verification capabilities and StrictDoc traceability (`docs/requirements/flagship.sdoc`, `STB-FLG-001`..`STB-FLG-018`): zero-GPI/zero-Python C++20 Direct Verilator (`native/direct/verilator_direct.hpp`) and Direct VeloSim (`native/direct/velosim_direct.hpp`) backends with `direct-codegen` / `direct-benchmark` CLI commands and managed multi-core `DirectSimSession`; native `Microsoft.Testing.Platform` (`dotnet test`) adapter (`SharpTestBench.TestingPlatform`); direct Verilog/SystemVerilog/VHDL RTL-to-C# port source generator (`RtlPortGenerator`, `STBGEN003`); Full AXI4 VIP + SPI/UART/I2C + TileLink-UL + Ethernet CRC-32 + UVM-lite (`TransactionDriver`, `OutOfOrderScoreboard`, `VirtualSequencer`); pure-C# GTKWave FST waveform codec & `.vcd`/`.vcd.gz`/`.fst` unified `WaveReader` for `diff-sim` and `inspect`; relational bit-vector `ConstraintModel` solver; bidirectional SystemVerilog DPI-C NativeAOT bridge (`DpiBridge.cs`, `examples/NativeAotDpiModel`); coverage-guided multi-core `ParallelRtlFuzzer`; `dotnet new sharptestbench` template; and `docs/MIGRATING_FROM_COCOTB.md`.
- Added nine advanced verification features (see `docs/INNOVATIONS.md`): incremental Roslyn SystemRDL (`.rdl`), IP-XACT (`.ipxact.xml`) & packed-struct (`.stbstruct.xml`) codegen with CSR mirrors (`STBGEN002`); native-paced valid/ready stream burst bridge (`native/streams.inc`, ABI bit 7); closed-loop coverage-guided `BitConstraint<W>` / `CoverageGuidedGenerator<T>` and deterministic `ddmin` `SequenceShrinker`; SVA-in-C# `TemporalMonitor` with rolling ring-buffer traces and GTKWave `.gtkw` export; provider-backed simulator state checkpointing & forked fault experiments (`native/checkpoints.inc`, ABI bit 8); `diff-sim` VCD differential & X-optimism detector; `inspect` self-contained interactive HTML Verification Explorer; `DirectAotHost` & `examples/NativeAotCounter` zero-`hostfxr` NativeAOT testbenches; and the `SharpTestBench.Protocols` generic-math VIP package (AXI-Stream, AXI4-Lite, APB, Wishbone, and `ProtocolScoreboard`).
- Upgraded SDK pin to .NET 11.0.100 GA (`global.json` and Endurance pins, with pinned `.NET 10.0.15` runtime support for isolated Endurance setup), multi-targeted `SharpTestBench` for `net10.0;net11.0` (C# 15), upgraded standalone `SharpTestBench.Runner` to `net11.0` NativeAOT (`UseOptimizedPublish`, `KillOnParentExit`, `WaitForExitStatusAsync`), and fixed runtime/native/tooling audit findings (`OrderedDictionary` write order, `BoundedCapture` disposal/context safety, `cs_bind_gpi` retry handle cleanup, and generator/binding guards).
- Added typed owned/borrowed Gather and Select with joined asynchronous cleanup, aggregate failure retention and a released cocotb 2.1 executable oracle (#44).
- Added checked direct VPI packed transfers, ordered numeric batches and reusable read snapshots, native adjustable clocks, and linear four-state text conversion (#17, #19, #53). Retained portable C++20/O3/LTO/vectorization and conservative backend fallbacks.
- Added native clock lifecycle failure injection and managed/native pulse equivalence; platform CI exercises the native-clock AXI workload and isolated DLL dependencies.

- Added platform-aware host loading/building, Windows/macOS native CI gates, an SDK pin, prerequisite doctor and real counter example toward cross-platform alpha.

- Added reverse-order fixture scopes, resource ownership, bounded async teardown and combined failure reporting (#31).

- Migrated managed checks to 361 xUnit cases with locked dependencies and an isolated failure-reporting probe (#41).

- Centralized 20 simulator capabilities with conservative unknown-product guards and per-feature evidence (#15).

- Added four-backend Python timing comparisons for scheduled writes and same-time timers, plus Icarus force/deposit ordering (#7).
- Added VCD capture with linked JSON/JUnit artifacts on Icarus, Verilator, GHDL and NVC (#30).

- Added opt-in JSON Lines logs with test/job identity, simulation time, source locations and exception details (#28).

- Preserved case seeds across selection; added exact-name selection, discovery-only listing and richer result identity (#33).

- Added typed functional coverage bins, goals and per-test JSON export with HDL fixture checks (#29).

- Added reusable completion triggers, typed job-local state and current-job introspection (#4, #5).
- Documented and tested cooperative cancellation/kill boundaries (#2).
- Expanded seeded scheduler teardown and synchronization fairness stress (#6, #40).
- Added regression stages, selection and failure policies with fresh-process CI tests (#32).

- Published repository structure, solution, CI, contribution guidance and GitHub task index.
- Added simulator-thread-checked SimJob.SetName for typed and untyped jobs (#3).

# v0.8.0-alpha

- Renamed CocotbSharp to SharpTestBench, including namespace, assembly, NuGet and native host.
- Added named packed-struct schemas with automatic offset calculation and checked field widths.
- Added managed clock period/duty updates at cycle boundaries.
- Preserved original release evidence; see docs/MIGRATION_0_8.md for breaking identifiers.

# v0.7.0-alpha

- Native Verilator packed-range inference and typed inferred array views.
- HDL roots/packages/drivers/loads queries with explicit discovery status.
- Automatic bit views preserve simulator-visible index direction.
- Real package member and independent HDL packed-selection tests; native metadata boundary/lifetime tests.
- Original packed struct fields and unsupported connectivity remain open; see docs/DISCOVERY.md.

# Changelog

## 0.6.0-alpha

- Add explicit typed packed array/struct-field views with checked layout and indices.
- Compose sibling field deposits with queued whole-vector writes; preserve untouched X/Z.
- Fix the ReadWrite lost-update case found on NVC; retain phase-local submitted values.
- Make write-registration failure leave no pending writes or preview state.
- Verify HDL-side array indexes/member aliases and compiler field-width rejection.
- Add 20-step three-stage delta regressions and exact Python/Icarus trace comparison.
- Verify all 81 ordered std_logic driver-resolution pairs on NVC and GHDL.


## 0.5.0-alpha

- Add packed value/unknown/high-Z transfers across the managed/native boundary,
  eliminating managed binary-string conversion for typed vector reads/writes.
- Negotiate the new ABI feature and reject older native hosts with an upgrade message.
- Validate native buffer lengths, widths, masks, padding, actions and constants.
- Verify independent string/packed comparisons at 73/256/4096 bits, deferred writes,
  nine-state rejection, 18 native boundary checks and installed package X/Z transfers.
- Measure 22.2×/36.4× improvement for targeted 256/4096-bit immediate C# round trips;
  native GPI still uses strings and full-project performance remains unmeasured.


## 0.4.0-alpha

- Route all managed simulator calls through a versioned C ABI; validate the ABI and
  required GPI symbols before scheduling tests. Normalize native integers to int64.
- Expose qualified object names, native type names and optional definition metadata.
- Fix native-host discovery with nonempty simulator library paths; set an ELF SONAME.
- Add isolated failure tests for mismatched ABI, missing GPI exports, all callback
  registration kinds, failed Timer task cleanup and signed 64-bit transport.
- Package the native interface, pinned headers and updated NuGet consumer.


## 0.3.0-alpha

- Typed SimJob<T> returns with nonblocking Result access and aggregate nested-group errors.
- Native signedness now distinguishes unavailable metadata from signed values.
- Explicit/null HDL ranges; native integer/enum adapters; nine-state and fixed-string
  byte/NUL transport; constant write guards and cached child/array handles.
- Recursive generated scope/record/array bindings and a four-simulator test matrix.
- NVC VHPI runner and explicit simulator requirements/skipped-test reasons.
- Early HDL termination produces failing JSON/JUnit; native host validates its environment
  and uses atomic output replacement during builds.
- Local NuGet package includes the Linux native host; isolated consumers execute on
  Icarus and NVC. Runner accepts custom test DLLs, HDL sources, tops and entry types.
- Force/release restricted to the verified Icarus contract after the NVC probe failed.
- Full portability, upstream conformance and native ABI improvements remain open.

## 0.2.0-alpha

- Fix child cancellation: implicit trigger waits now use an AsyncLocal task scope,
  and nested jobs link to the caller's token as well as the test token.
- Make omitted cancellation and explicit CancellationToken.None distinguishable
  in AsTask, ClockCycles, semaphore, lock and queue APIs. These signature changes
  require recompilation of consumers; alpha releases do not promise binary stability.
- Add names, completion status and exception access to SimJob.
- Add non-owning SimTasks.First, Combine and simulation-time WithTimeout, including
  a generic timeout overload retaining Task<T> results.
- Add TestContext.RunGroup with sibling cancellation and joined scope cleanup.
  A handled group exception does not fail its enclosing test. Publish child failure
  before task completion so cleanup exceptions cannot escape group supervision.
- Prevent ExpectedException from masking leaked tasks/native callbacks.
- Expand Icarus/Verilator suites to 26 passing cases plus one deliberate skip;
  retain three GHDL smoke cases and 1,826 value assertions.
- Add a repeatable 20-process cancellation/shutdown probe and negative leak check.
  No recurrence of the earlier native diagnostic; root cause remains open.
- Retain v0.1 benchmark results as historical measurements, not v0.2 claims.

## 0.1.0-alpha

Initial runnable managed runtime, typed values/signals, simulator triggers,
primitives, regression runner, generated bindings, pinned native GPI host,
three-simulator checks, Python timing parity probe and performance experiments.
