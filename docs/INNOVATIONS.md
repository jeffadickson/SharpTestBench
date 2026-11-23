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

[`src/SharpTestBench.Protocols`](../src/SharpTestBench.Protocols/SharpTestBench.Protocols.csproj) provides `IWidth`-generic bus functional models and scoreboards decoupled from the core runtime:

- `AxiStreamMaster<WData>` / `AxiStreamSlave<WData>` with `BackpressurePolicy` (`AlwaysReady`, `Periodic`, `Random`)
- `AxiLiteMaster<WAddr, WData, WStrb>` with concurrent AW/W handshaking and `AxiResponse` decoding
- `ApbMaster<WAddr, WData>` with SETUP/ACCESS phases, `PReady` wait states, and `PSlvErr`
- `WishboneMaster<WAddr, WData>` with `Ack`/`Err` handling
- `ProtocolScoreboard<T>` with ordered matching and drain checks
