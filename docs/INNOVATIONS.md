# Advanced Verification Features

This page documents the nine verification, code-generation, native-bridge, and observability capabilities implemented across `SharpTestBench`, `SharpTestBench.Generators`, `SharpTestBench.Protocols`, `native/`, and `SharpTestBench.Tools`.

## 1. Roslyn SystemRDL, IP-XACT & Packed-Struct Generator

[`RegisterAndStructGenerator`](../src/SharpTestBench.Generators/RegisterAndStructGenerator.cs) runs incrementally during C# compilation on `<AdditionalFiles>` ending in:

- **`.rdl`** (SystemRDL 2.0 subset: `addrmap`, `reg`, `field`, `[msb:lsb]`, `sw = rw|r|w|rclr|woclr`, `reset`, `@ offset`)
- **`.ipxact.xml`** (IEEE 1685 `<memoryMaps>/<memoryMap>/<addressBlock>/<register>/<field>`)
- **`.stbstruct.xml`** (`<PackedStruct>` with `<Field name="..." bits="..." />`)

Generated code emits strongly typed `readonly record struct` register values with `With<Field>(...)` overflow checks, a typed `*Mirror` CSR predictor enforcing `ReadWrite`, `ReadOnly`, `WriteOnly`, `WriteOneToClear`, and `ReadClear` access semantics, and typed `PackedField<WTotal, WField>` views. Invalid or overlapping bit specifications report `STBGEN002` at compile time.

## 2. Native-Paced Streaming DMA / Burst Bridge (ABI Feature Bit 7)

[`native/streams.inc`](../native/streams.inc) and [`NativeStreamBridge`](../src/SharpTestBench/NativeStreamBridge.cs) pace valid/ready bursts (`cs_v1_stream_drive_start`, `cs_v1_stream_capture_start`, `cs_v1_stream_stop`) across rising clock edges inside the C++20 bridge with zero managed callbacks per beat, supporting backpressure stalls, per-beat `PreIdleCycles`, `tlast`, and cycle watchdogs. Backends without ABI bit 7 automatically fall back to managed coroutine pacing.

## 3. Closed-Loop Coverage-Guided Randomization & Delta-Debugging Shrinker

[`ConstrainedRandom.cs`](../src/SharpTestBench/ConstrainedRandom.cs) provides:

- `BitConstraint<W>`: weighted ranges, power-of-two alignment, corner-value bias (`0`, `1`, `max-1`, `max`, MSB boundaries), and arbitrary predicates over `UInt<W>`.
- `CoverageGuidedGenerator<T>`: queries `CoveragePoint<T>.Snapshot()` in real time and biases candidate selection toward uncovered bins.
- `SequenceShrinker.ShrinkAsync<T>`: deterministic Zeller `ddmin` + optional per-element simplification that shrinks failing transaction sequences to a 1-minimal counterexample, paired with `SequenceShrinker.FormatReproducer` to emit standalone `[SimTest]` snippets.

## 4. Typed Temporal Assertions & Protocol Monitors ("SVA-in-C#")

[`TemporalMonitor`](../src/SharpTestBench/TemporalAssertions.cs) evaluates `Always`, `Never`, overlapping `ImpliesWithin`, `StableWhile`, `Until`, and edge predicates (`Rose`, `Fell`, `Changed`) in a single [`SignalReadBatch`](../src/SharpTestBench/SignalReadBatch.cs) crossing per clock cycle. Violations throw `TemporalAssertionException` with a rolling pre-failure ring-buffer trace table and `ExportGtkWaveSaveFile(...)` to emit a `.gtkw` file zoomed directly to the failure window.

## 5. Simulator State Checkpointing & Forked Fault Experiments (ABI Feature Bit 8)

[`native/checkpoints.inc`](../native/checkpoints.inc) and [`StateCheckpointManager`](../src/SharpTestBench/StateCheckpoint.cs) expose a provider-backed checkpoint ABI (`cs_v1_checkpoint_register_provider`, `cs_v1_checkpoint_supported`, `cs_v1_checkpoint_save`, `cs_v1_checkpoint_restore`, `cs_v1_checkpoint_discard`) gated by `SimulatorFeature.StateCheckpoint`. `RunForkedAsync` runs isolated fault-injection or branch experiments from a single saved state, restoring cleanly between and after branches.

## 6. Multi-Simulator Differential & X-Optimism Detector (`diff-sim`)

[`DiffSimCommand`](../tools/SharpTestBench.Tools/DiffSimCommand.cs) and [`VcdParser`](../tools/SharpTestBench.Tools/VcdParser.cs) compare VCD traces across two simulator runs (`--sims icarus,verilator`) or existing VCD files (`--left ... --right ...`), identifying the exact first divergent timestamp, signal, and differing bit indices, and distinguishing **X-optimism** (`x`/`z` vs. `0`/`1`) from hard value mismatches.

## 7. Unified Interactive Verification Timeline (`inspect`)

[`InspectCommand`](../tools/SharpTestBench.Tools/InspectCommand.cs) fuses `results.json`, `events.jsonl`, `results.coverage.json`, primary `.vcd`, and optional `--compare-vcd` into a single offline, self-contained HTML explorer featuring an interactive HTML5 Canvas waveform viewer (zoom/pan/radix/filter/X-Z hazard colors), click-to-jump structured logs, coverage bars, and differential mismatch tables.

## 8. NativeAOT Direct-Hosted Testbenches (Zero-`hostfxr`)

[`DirectAotHost`](../src/SharpTestBench/DirectAotHost.cs) provides reflection-free test registration, deterministic seeding/filtering, and source-generated JSON reporting so testbenches such as [`examples/NativeAotCounter`](../examples/NativeAotCounter/README.md) compile directly with `.NET 11` NativeAOT (`PublishAot=true`, `NativeLib=Shared`) and export `sharptestbench_initialize` without `hostfxr` or CoreCLR hosting.

## 9. Typed Generic-Math Protocol VIP Package (`SharpTestBench.Protocols`)

[`src/SharpTestBench.Protocols`](../src/SharpTestBench.Protocols/SharpTestBench.Protocols.csproj) provides `IWidth`-generic and arbitrary-width bus functional models, DMA address spaces, auto-wiring `FromPrefix` binders, `DirectSimSession` pin adapters (`DirectProtocolClock`, `DirectBitPin`, `DirectVectorPin<W>`, `DirectWidePin`, `DirectPinResolver`), and scoreboards:

- **AMBA / AXI & `cocotbext-axi` parity**: `AddressSpace` (`MemoryRegion`, `SparseMemoryRegion`, `PeripheralRegion`, `MemoryWindow`, `MemoryPool`), `Axi4Master`/`Axi4SlaveMemory`/`Axi4Bus` (`FIXED`/`INCR`/`WRAP`, 256-beat, narrow/unaligned strobes, 4KB/wrap checker), `Axi4PipelinedMaster`/`Axi4Ram`, `Axi3Master`/`Axi3Ram`, `AxiLiteMaster`/`AxiLitePipelinedMaster`/`AxiLiteRam`/`AxiLiteMonitor`, `AxiStreamSource`/`AxiStreamSink`/`AxiStreamMonitor`/`AxiStreamFrame`, `ApbMaster`/`ApbSlave`/`ApbMonitor`, and `WishboneMaster`/`WishboneSlave` (including pipelined B4 `STALL`).
- **PCIe (`cocotbext-pcie` parity)**: `Tlp`/ECRC, full Config Space & Capabilities, `PcieRootComplex`, `PcieSwitch` (routing, BAR/bridge windows), multi-function `PcieEndpoint`/`PcieDevice` with DMA/P2P/MSI/MSI-X, Xilinx UltraScale+ (`UltraScalePlusPcieDevice` RQ/RC/CQ/CC), and Intel Stratix 10 / P-Tile (`Stratix10PcieDevice`, `PTilePcieDevice`).
- **Ethernet (`cocotbext-eth` parity)**: `MiiSource`/`MiiSink`/`MiiPhy`, `GmiiSource`/`GmiiSink`/`GmiiPhy` (with MII mode), `RgmiiSource`/`RgmiiSink`/`RgmiiPhy` (DDR & SDR), `XgmiiSource`/`XgmiiSink` (32/64-bit with DIC/IFG), `EthMac`, `PtpClock`, and `MdioMaster`/`MdioSlave`/`MdioPhy` (Clause 22 & 45).
- **Serial, SoC, Debug & Memory VIPs**: `UartSource`/`UartSink`/`UartTransceiver` (5–9b, parity, break), `I2cMaster`/`I2cDevice`/`I2cMemory` (7/10-bit, repeated START, clock stretching), `SpiMaster`/`SpiSlave`, `QspiMaster`/`QspiFlashSlave`, `TileLinkUH*`/`TileLinkC*` (atomics & A–E coherence), `AhbMaster`/`AhbSlave`/`AhbRam`/`AhbMonitor`, `AvalonMm*`/`AvalonSt*`, `JtagMaster`/`JtagTapSlave`, `CanTransceiver` (2.0A/B & FD), `UsbUtmiHost`/`UsbUtmiDevice`, `SramModel`, `SdramModel`, `DdrMemoryModel`, `HyperBusMaster`/`HyperBusSlave`, and `ProtocolScoreboard<T>`.

## 10. Direct Verilator & VeloSim Backends (Zero-GPI / Zero-Python)

[`native/direct/direct_core.hpp`](../native/direct/direct_core.hpp), [`native/direct/verilator_direct.hpp`](../native/direct/verilator_direct.hpp), [`native/direct/velosim_direct.hpp`](../native/direct/velosim_direct.hpp), and [`DirectSimulation.cs`](../src/SharpTestBench/DirectSimulation.cs) eliminate VPI/GPI and Python overhead on Verilator and `jeffadickson/VeloSim`:

- **Direct Verilator C++20**: binds top-level scalar ports (`CData`/`SData`/`IData`/`QData`) directly to `V<Top>` pointers, invokes `eval()` directly, supports `VerilatedFstC` trace dumping, native clock-paced stream bursts, and `VerilatedSave`/`VerilatedRestore` binary checkpoints.
- **Direct VeloSim C++20 & Managed In-Process**: adapts VeloSim's `vsrtl::Model` (preserving 4-state `v/x/z` words, `force`/`release`, `dumpVcd`, and `VSCP` binary checkpoints) AND provides `IDirectSimModel` / `DirectSimSession` for VeloSim's 100% managed C# models with **multi-core parallel execution** (`DirectSimSession.RunParallelAsync`) and zero shared global state.
- **`direct-codegen` CLI** ([`DirectCodegenCommand.cs`](../tools/SharpTestBench.Tools/DirectCodegenCommand.cs)): emits ready-to-compile C++20 harnesses for `--backend verilator` (`--trace-fst`) and `--backend velosim`.

## 11. Native `Microsoft.Testing.Platform` (`dotnet test`) Adapter & RTL Port Source Generator

- [`SharpTestBench.TestingPlatform`](../src/SharpTestBench.TestingPlatform/SharpTestBenchTestFramework.cs) implements `ITestFramework` and `IDataProducer` for `Microsoft.Testing.Platform`, enabling native `dotnet test` and Visual Studio / Rider / VS Code Test Explorer discovery (`--list-tests`), filtering, deterministic per-test seeding, skip reporting, timing telemetry, and parallel execution of `[DirectSimTest]` methods.
- [`RtlPortGenerator`](../src/SharpTestBench.Generators/RtlPortGenerator.cs) (`STBGEN003`) parses Verilog (`.v`), SystemVerilog (`.sv`), and VHDL (`.vhd`/`.vhdl`) `<AdditionalFiles>` directly during C# compilation to emit compile-time width-checked `<Module>Dut` handles, parameter constants, port schemas, and `DirectSimSession` binders.

## 12. Full AXI4 VIP, Pure-C# FST Waveform Codec & Relational Bit-Vector Constraint Solver

- **Full AXI4 VIP** ([`Axi4Full.cs`](../src/SharpTestBench.Protocols/Axi4Full.cs)): compile-time width-checked 5-channel `Axi4Bus`, `Axi4Master`, sparse byte-addressed `Axi4SlaveMemory`, and `Axi4ProtocolChecker` supporting `FIXED`/`INCR`/`WRAP` bursts up to 256 beats, narrow/unaligned byte strobes, transaction ID propagation, and 4KB boundary / `WRAP` legality checks.
- **Native FST Waveform Support** ([`FstCodec.cs`](../tools/SharpTestBench.Tools/FstCodec.cs)): pure-C# GTKWave FST binary reader/writer + unified `WaveReader` supporting `.vcd`, `.vcd.gz` (VeloSim `openVcdGz`), and `.fst` across both `diff-sim` (including cross-format `.vcd` vs `.fst` X-optimism detection) and `inspect`.
- **Relational Bit-Vector Constraint Solver** ([`ConstraintSolver.cs`](../src/SharpTestBench/ConstraintSolver.cs)): deterministic interval-propagation + backtracking solver supporting alignment, modulo, bitmasks, finite allowlists, non-overflowing linear sum bounds (`offset + bytes <= 4096`), `AllDifferent`, implications, weighted distributions, soft preferences, and `UnsatisfiableConstraintException`.

## 13. StrictDoc Requirements Traceability

Stable requirements `STB-FLG-001` through `STB-FLG-023` linking all flagship, innovation, and protocol VIP implementations to their unit and live VPI integration suites live in [`docs/requirements/flagship.sdoc`](../docs/requirements/flagship.sdoc) and are registered in [`docs/requirements/strictdoc_config.py`](../docs/requirements/strictdoc_config.py).
