# Resume SharpTestBench development

Read this file at the start of every new chat, Codex session, or VS Code agent session. Before EVERY commit, update this file with the actual current work, validation, remaining tasks and delivery state. Commit the updated prompt with the work. Do not merely change a timestamp or copy old results as fresh validation.

## Stream recovery (STB-FLG-031, 2026-12-12)

Local check-in on a9b08fa. AXI clear retains the offered frame. Reset aborts
interrupted AXI and Ethernet transmissions. Cancellation preserves buffered
bytes and disposal releases outstanding waits. See [verification and usage](docs/protocol-isolation.md).
Windows Release with SDK 11.0.101 outside the checkout (11.0.100 unavailable,
pin unchanged) passed 748/748 including ten new cases and VeloSim direct.
The net11 audit probe passed 192 seeded trials. Managed Protocols coverage
was 81.10% lines and 68.58% branches. Both manual mutations were detected.
StrictDoc exported 196 pages in WSL. The requirement remains draft.
Repeat under the exact pin and on Linux for cross-platform evidence.
No separate Verilator run, push, hosted CI or PR changes.

## PCIe readiness and tag recovery (STB-FLG-030, 2026-12-12)

Local check-in on add98b1. PciePort.WaitForRequestReadyAsync optionally stalls
locally initiated non-posted operations before tag allocation. The existing
send exception cleanup passed baseline stress. A peer that has already accepted
a request must still complete it. See [usage and evidence](docs/protocol-isolation.md).
Release builds net10/net11 clean, 738 Windows tests passed, two manual
mutations detected, managed Protocols coverage 79.99% lines and 67.14%
branches. Native WSL StrictDoc export passed. No push or hosted CI.
The separate upstream Icarus reproducer exercised actual task cancellation.
Keep PR #62 untouched.

## PCIe completions (STB-FLG-029, 2026-12-12)

Local check-in based on e187ee2. Split I/O at DWORD boundaries, complete
unsupported operations, reject short reads and honor asynchronous dispatch
cancellation. See [comparison and evidence](docs/protocol-isolation.md).
735 Windows tests passed, 234 .NET 11 round trips matched, Protocols coverage
79.97% lines and 67.13% branches. StrictDoc passed in native WSL. Upstream
exceptional-send tag retention reproduced with an isolated peer. No upstream
submission or live cocotb run. Retain the outstanding-tag caveat for silent
peers. Keep CI disabled and PR #62 untouched.

## Protocol isolation (STB-FLG-028, 2026-12-12)

Issue #68, based on main 3f4e4ad, prepared for normal main push. Pool releases
now verify ownership, PCIe writes honor sparse masks and outstanding tags
cannot be reused. See [verification and limits](docs/protocol-isolation.md).
Protocols Release net10/net11 built cleanly. Windows SharpTestBench.Tests
passed 731/731 with Coverlet Protocols 79.13% lines and 66.35% branches.
Three manual mutations detected after strengthening the wraparound case.
Stryker discovery failed. StrictDoc 0.30.4 passed on native WSL only.
Follow up on tests/Native vs tests/native and missing peer completions.
Keep hosted CI disabled and PR #62 untouched.

## Live VeloSim VPI & Zero-GPI DirectSim Integration + 9-Protocol RTL Verification (`STB-FLG-027`, 2026-12-06)

Base commit on `main`: `6fe3675` (+ sibling `J:\dev\VeloSim` `vpi.cpp` / `velosim_direct_capi.h` / `vpi_user.h` / `external_model.h` runtime extensions). This change set wires **VeloSim** live into SharpTestBench's simulator runner (`--sim velosim`) and in-process zero-GPI `NativeDirectSimModel`, and expands `tests/ProtocolRtlIntegration/` and `tests/SharpTestBench.Tests/` to **9 live protocol RTL suites** verified end-to-end across **VeloSim VPI**, **Icarus Verilog VPI**, and **in-process VeloSim DirectSim**:
- **VeloSim VPI & C ABI (`J:\dev\VeloSim\native\rtl\`)**: Added `velosim_direct_capi.h` (`vs_direct_*` C ABI), extended `vpi_user.h` / `external_model.h` / `vpi.cpp` with `Model::runVpi()`, IEEE 1800 pre-NBA `cbValueChange` input-edge dispatch + post-NBA output/RW scheduling, `cbAfterDelay`/`cbNextSimTime`/`cbReadWriteSynch`, fixed `invoke(*h)` before `h->active = false`, and added `<cstring>` for GCC 16.
- **SharpTestBench VeloSim Backend (`tools/SharpTestBench.Tools/VeloSimBuildCommand.cs`, `LegacyRunCommand.cs`, `src/SharpTestBench/DirectSimulation.cs`, `native/direct/velosim_direct.hpp`)**: Implemented `--sim velosim` (`rtl-export` + C++20 compilation against `stb_vpi.cpp` + static winpthread linking on Windows), `NativeDirectSimModel` unmanaged C ABI loader (`delegate* unmanaged[Cdecl]`), removed `.ConfigureAwait(false)` on simulator-bound protocol awaits (`SerialProtocols.cs`, `Axi4Full.cs`, `TileLinkAndEthernet.cs`, `UvmLite.cs`), and kept `DirectProtocolClock.RunUntilAsync` on the owning thread without spurious thread hops (`PortPins.cs`).
- **9 Protocol RTL Suites & Fixtures (`tests/Fixtures/protocols/`, `tests/ProtocolRtlIntegration/Entry.cs`, `tests/SharpTestBench.Tests/VeloSimDirectIntegrationTests.cs`)**: Added 7 new SystemVerilog DUTs (`apb_regbank.sv`, `wb_sram.sv`, `spi_echo.sv`, `uart_echo.sv`, `jtag_tap.sv`, `tl_ul_mem.sv`, `axi4_burst_sram.sv`) and 9 matching `velosim.rtl.v1` JSON IRs, 7 new `[SimTest]` live VPI tests (now 9 total), and 10 in-process `VeloSimDirectIntegrationTests` (all 9 protocols + 4-worker parallel `DirectSimSession.RunParallelAsync`).
- **StrictDoc & Docs**: Added `STB-FLG-027` to `docs/requirements/flagship.sdoc`, registered `tests/Fixtures/protocols/**`, `VeloSimBuildCommand.cs`, `LegacyRunCommand.cs`, and `VeloSimDirectIntegrationTests.cs` in `docs/requirements/strictdoc_config.py`, and updated `CHANGELOG.md`.

Validation freshly executed on this Windows host (`.NET 10.0.15` / `11.0.100`, MSYS2 UCRT64 `g++` 16.2.0 / `iverilog` / `vvp`, sibling `J:\dev\VeloSim`):
- `dotnet build J:\dev\VeloSim\src\VeloSim.Tools\VeloSim.Tools.csproj -c Release`: PASS (`0 Warning(s), 0 Error(s)`).
- `dotnet test J:\dev\VeloSim\tests\VeloSim.Tests\VeloSim.Tests.csproj -c Release --filter "FullyQualifiedName~ExternalInterfaceTests"`: `3 passed, 1 skipped` (`SameSourceExternalModelAndIndependentHeaderPluginMatchIcarus`), `1 failed` (pre-existing non-admin Windows symlink privilege failure in `SdkRejectsLinkedOutputAndParents`).
- `g++ -std=c++20 -O2 -Wall -Wextra -Werror tests\native\test_direct_backends.cpp -o build\test_direct_backends.exe` & run: PASS (`DIRECT_VERILATOR_AND_VELOSIM_CPP20_OK`).
- `dotnet build SharpTestBench.slnx -c Release -p:RestoreLockedMode=true --disable-build-servers -m:2`: PASS (**0 Warning(s), 0 Error(s)**).
- `dotnet run --project tests\SharpTestBench.Tests -c Release --no-build`: PASS (**727/727 passed**, 0 errors, 0 failed, 0 skipped; includes 10/10 `VeloSimDirectIntegrationTests`).
- `dotnet run --project tools\SharpTestBench.Tools -c Release --no-build -- documentation --managed-only`: PASS (`C# XML valid; 0 existing undocumented public members; 0 backlog entries resolved.`).
- Live 9-protocol VPI suites via `SharpTestBench.Tools -- run --no-build` (after final code edit):
  - `--sim velosim`: **9/9 PASS** (`AxiLiteRtl_DrivesAxiMemory` `steps=266`, `AxisRtl_DrivesForencichAxisRegister` `steps=156`, `ApbRtl_DrivesApbRegBank` `steps=156`, `WishboneRtl_DrivesWbSram` `steps=156`, `SpiRtl_DrivesSpiEcho` `steps=786`, `UartRtl_DrivesUartEcho` `steps=1606`, `JtagRtl_DrivesJtagTap` `steps=3206`, `TileLinkUlRtl_DrivesTlUlMem` `steps=186`, `Axi4FullRtl_DrivesAxi4BurstSram` `steps=376`).
  - `--sim icarus`: **9/9 PASS** (`AxiLiteRtl_DrivesAxiMemory` `steps=256`, `AxisRtl_DrivesForencichAxisRegister` `steps=156`, `ApbRtl_DrivesApbRegBank` `steps=156`, `WishboneRtl_DrivesWbSram` `steps=156`, `SpiRtl_DrivesSpiEcho` `steps=786`, `UartRtl_DrivesUartEcho` `steps=1606`, `JtagRtl_DrivesJtagTap` `steps=3206`, `TileLinkUlRtl_DrivesTlUlMem` `steps=186`, `Axi4FullRtl_DrivesAxi4BurstSram` `steps=376`).
- `docs/requirements/flagship.sdoc` file relation check: PASS (`STRICTDOC_FILES_OK count=156`).

## Formal Verification of `SharpTestBench.Protocols` with Dafny 4.11 + Lean 4.36 (`STB-FLG-024`–`STB-FLG-026`, 2026-12-05)

Base commit on `main`: `08dc28f`. This change set extracts and formally verifies the pure algorithmic, codec, routing, address-translation, and coherence state-machine cores of `SharpTestBench.Protocols` using **Dafny 4.11.0** (`formal/dafny/*.dfy`) and **Lean 4.36.0** (`formal/lean/SharpTestBenchFormal/*.lean`) behind a zero-NuGet internal C# kernel layer (`src/SharpTestBench.Protocols/Verified/DafnyRuntimeShim.cs`, `VerifiedKernels.g.cs`) while preserving 100% public API compatibility and `CS1591` / `TreatWarningsAsErrors=true`:
- **Milestone 1 (`STB-FLG-024`)**: `AddressSpaceCore` + `AddressSpace.lean` (`AddressSpace`, `MemoryWindow`, `MemoryPool`), `JtagTapCore` + `JtagTap.lean` (`JtagTapTransitions`), and `HyperBusCaCore` + `HyperBusCa.lean` (`HyperBusMaster`, `HyperBusSlave`).
- **Milestone 2 (`STB-FLG-025`)**: `Axi4Core` + `Axi4.lean` (`Axi4Full.cs`, `AxiExtended.cs`) and `PcieCore` + `Pcie.lean` (`PcieTypes.cs`, `PcieConfigSpace.cs`, `PcieCore.cs`).
- **Milestone 3 (`STB-FLG-026`)**: `TileLinkCCore` + `TileLinkC.lean` (`TileLinkExtended.cs`), `XgmiiDicCore` + `XgmiiDic.lean` (`EthInterfaces.cs`), `CanCore` + `Can.lean` (`CanFrame`), and `UsbCore` + `Usb.lean` (`UsbPacket`), plus differential Lean 4 oracle (`OracleMain.lean` -> `stb_oracle.exe`) and `tests/SharpTestBench.Tests/FormalDifferentialTests.cs`.
- **StrictDoc & Docs**: Added `STB-FLG-024`–`STB-FLG-026` to `docs/requirements/flagship.sdoc`, registered `formal/**` and `FormalDifferentialTests.cs` in `docs/requirements/strictdoc_config.py`, and documented pinned tools/theorems in `formal/README.md`.
- **Windows VPI Fixes**: Added `RTLD_GLOBAL` (`native/platform.h`), `-DPLI_DLLISPEC=` / `-lvpi -Wl,-u,vpip_set_callback -Wl,--export-all-symbols` (`tools/SharpTestBench.Tools/NativeBuildCommand.cs`), and staged `CS_GPI_LIBRARY` update (`tools/SharpTestBench.Tools/LegacyRunCommand.cs`).

Validation executed in this Windows host (Dafny `4.11.0`, Z3 `5.5.0`, Lean `v4.36.0` / Lake `5.0.0`, MSYS2 UCRT64 `iverilog` / `g++`):
- `powershell -NoProfile -ExecutionPolicy Bypass -File formal/scripts/translate_dafny.ps1`: PASS (**222 verified obligations, 0 errors** across 9 modules; 0 `{:verify false}`, 0 `assume`).
- `lake build` (`36 jobs`) & `lake env lean SharpTestBenchFormal/AxiomAudit.lean`: PASS (`0 errors`, `0 sorry`, `0` custom axioms).
- `dotnet build SharpTestBench.slnx -c Release -p:RestoreLockedMode=true --disable-build-servers -m:2`: PASS (**0 Warning(s), 0 Error(s)**).
- `dotnet run --project tests/SharpTestBench.Tests -c Release --no-build`: PASS (**717/717 passed**, 0 errors, 0 failed, 0 skipped; includes `FormalDifferentialTests` + `stb_oracle.exe`).
- `dotnet run --project tools/SharpTestBench.Tools -c Release --no-build -- documentation --managed-only`: PASS (`C# XML valid; 0 existing undocumented public members; 0 backlog entries resolved.`).
- Live Icarus Verilog VPI RTL integration (`native-build` + `ProtocolRtlIntegration`):
  - `AxiLiteRtl_DrivesAxiMemory`: PASS (`CS_TEST passed AxiLiteRtl_DrivesAxiMemory steps=256 seed=1`, 1 passed, 0 failed).
  - `AxisRtl_DrivesForencichAxisRegister`: PASS (`CS_TEST passed AxisRtl_DrivesForencichAxisRegister steps=156 seed=3`, 1 passed, 0 failed).

## Full `cocotbext-*` Protocol Parity, SoC/FPGA/Debug/Memory VIP Suite, DirectSim/VPI Auto-Wiring, and Live Icarus RTL Integration (2026-12-05)

Base commit on `main`: `eb83008`. This commit builds on top of the zero-cocotb/zero-Python baseline (`STB-FLG-018`) to deliver complete C# parity with Alex Forencich's `cocotbext-*` ecosystems plus SoC, debug, field, and memory VIPs in `SharpTestBench.Protocols` (`STB-FLG-019`–`STB-FLG-023`), all compiling with `CS1591` & `TreatWarningsAsErrors=true` across `net10.0;net11.0`:
- **`cocotbext-axi` Parity, `DirectSimSession` Adapters & AMBA/Wishbone VIPs (`STB-FLG-019`)**:
  - Added `DirectProtocolClock`, `DirectBitPin`, `DirectVectorPin<W>`, `DirectWidePin`, and `DirectPinResolver` (`FromPrefix` across both live VPI `ModuleHandle` and `DirectSimSession`) in `src/SharpTestBench.Protocols/PortPins.cs`.
  - Added `AddressSpace.cs` (`AddressSpace`, `MemoryRegion`, `SparseMemoryRegion`, `PeripheralRegion`, `MemoryWindow`, `MemoryPool`) for DMA/BAR/multi-region mapping.
  - Added arbitrary-width `Axi4PipelinedMaster`, `Axi4Ram`, `Axi3Master`, `Axi3Ram`, `Axi3Bus` (`AxiExtended.cs`), `AxiLitePipelinedMaster`, `AxiLiteRam`, `AxiLiteMonitor` (`AxiLite.cs`), `AxiStreamSource`/`Sink`/`Monitor`/`Frame` extensions (`AxiStream.cs`), `ApbSlave`/`ApbMonitor`, and pipelined Wishbone B4 `WishboneSlave` with `STALL` (`ApbAndWishbone.cs`).
- **`cocotbext-pcie` Parity & FPGA Hard IP Models (`STB-FLG-020`)**:
  - `src/SharpTestBench.Protocols/Pcie/` (`PcieTypes.cs`, `PcieConfigSpace.cs`, `PcieCore.cs`, `XilinxUltraScalePcie.cs`, `IntelPcie.cs`): Gen1–5 `Tlp` framing & ECRC, `PcieConfigSpace` + PCIe/MSI/MSI-X capabilities, `PcieRootComplex`, `PcieSwitch` (routing, Type 0/1 config, BAR/bridge windows), multi-function `PcieEndpoint`/`PcieDevice` (DMA, P2P, MSI/MSI-X), `UltraScalePlusPcieDevice` (RQ/RC/CQ/CC), and `Stratix10PcieDevice`/`PTilePcieDevice` (Avalon-ST).
- **`cocotbext-eth` Parity (`STB-FLG-021`)**:
  - `src/SharpTestBench.Protocols/Ethernet/` (`EthFrames.cs`, `EthInterfaces.cs`, `EthMacAndPtp.cs`): `EthFrame`, `MiiSource`/`Sink`/`Phy`, `GmiiSource`/`Sink`/`Phy` (including MII mode), `RgmiiSource`/`Sink`/`Phy` (DDR & SDR), `XgmiiSource`/`Sink` (32/64-bit DIC/IFG), `EthMac`, `PtpClock` (IEEE 1588), and Clause 22/45 `MdioMaster`/`MdioSlave`/`MdioPhy`.
- **Serial (`cocotbext-uart`/`cocotbext-i2c`) & SoC/Debug/Memory VIPs (`STB-FLG-022`)**:
  - Extended `SerialProtocols.cs` (`UartParity`, 5–9b + break `UartTransceiver`, `I2cMaster` read/repeated-START/10-bit/clock-stretch) and added `SerialExtended.cs` (`UartSource`/`Sink`/`Config`, `I2cDevice`/`I2cMemory`, `SpiSlave`, `QspiMaster`/`QspiFlashSlave`).
  - Added `src/SharpTestBench.Protocols/Extra/`: `TileLinkExtended.cs` (`TileLinkUH*` atomics, `TileLinkC*` A–E coherence), `Ahb.cs` (`AhbBus`/`Master`/`Slave`/`Ram`/`Monitor`), `Avalon.cs` (`AvalonMm*`, `AvalonSt*`), and `DebugAndMemory.cs` (`JtagMaster`/`TapSlave`, `CanTransceiver` 2.0/FD, `UsbUtmiHost`/`Device`, `SramModel`, `SdramModel`, `DdrMemoryModel`, `HyperBusMaster`/`Slave`).
- **Verification & StrictDoc (`STB-FLG-019`–`STB-FLG-023`)**:
  - Added unit suites `tests/SharpTestBench.Tests/ProtocolAxiParityTests.cs`, `ProtocolPcieTests.cs`, `ProtocolEthernetTests.cs`, `ProtocolSerialAndExtraTests.cs`, and live IEEE 1800 VPI integration tests in `tests/ProtocolRtlIntegration/` (`AxiLiteRtl_DrivesAxiMemory` on `examples/AxiMemory/axi_memory.sv` and `AxisRtl_DrivesForencichAxisRegister` on Forencich `axis_register.v`).
  - Updated `SharpTestBench.Protocols.csproj`, `README.md`, `docs/INNOVATIONS.md`, `docs/MIGRATING_FROM_COCOTB.md`, `CHANGELOG.md`, `docs/requirements/flagship.sdoc` (`STB-FLG-019`–`STB-FLG-023`), and `docs/requirements/strictdoc_config.py`.

Validation executed in this Linux VM (SDK 11.0.100 + runtime 10.0.15, Icarus Verilog 12.0, pushed to `origin/main`):
- `dotnet build SharpTestBench.slnx -c Release -p:RestoreLockedMode=true --disable-build-servers -m:2`: PASS (**0 Warnings, 0 Errors**).
- `dotnet run --project tests/SharpTestBench.Tests -c Release --no-build`: PASS (**710/710 passed**, 0 failed, 0 errors, 0 skipped; covers existing suites + `ProtocolAxiParityTests`, `ProtocolPcieTests`, `ProtocolEthernetTests`, `ProtocolSerialAndExtraTests`).
- `dotnet run --project tools/SharpTestBench.Tools -c Release --no-build -- documentation --managed-only`: PASS (`C# XML valid; 0 existing undocumented public members; 0 backlog entries resolved.`).
- Live Icarus Verilog VPI RTL integration (`native-build` + `ProtocolRtlIntegration`):
  - `AxiLiteRtl_DrivesAxiMemory` (`examples/AxiMemory/axi_memory.sv`, `--top axi_memory`): PASS (`steps=256 seed=1`, 1 passed, 0 failed).
  - `AxisRtl_DrivesForencichAxisRegister` (`examples/AxisRegister/axis_fixture.sv` + `tests/Fixtures/verilog-axis/axis_register.v`, `--top axis_mode2`): PASS (`steps=156 seed=2`, 1 passed, 0 failed).

## Complete Cocotb/Python Elimination, Flagship Verification Pillars, Verilator & VeloSim Direct Backends, API XMLDoc Cleanup, and StrictDoc Update (2026-11-22)

Base commit on `main`: `68fecdb` (4 `.NET 11` audit follow-ups + 9 innovation features).
This uncommitted change set eliminates all `cocotb` and Python runtime/build dependencies, implements all flagship verification pillars, clears the entire 445-member XMLDoc debt to 0, and updates StrictDoc (`docs/requirements/flagship.sdoc`, `STB-FLG-001`..`STB-FLG-018`):
- **Complete Cocotb & Python Elimination (`STB-FLG-018`)**:
  - Deleted `third_party/` (`cocotb-source.tar.gz`, `COCOTB-LICENSE`, `UPSTREAM.json`), `native/upstream/`, `tools/SharpTestBench.Tools/CocotbAdapter.cs`, `PrepareUpstreamCommand.cs`, and `OracleFixturesCommand.cs`.
  - Replaced with a pure MIT standalone C++20 IEEE 1800 VPI backend (`native/gpi_abi.h`, `native/vpi_user.h`, `native/stb_vpi.cpp` -> `build/libsharptestbench_vpi.so` implementing all 37 `gpi_*` symbols + `vlog_startup_routines` bootstrap), updated `native/abi.cpp` to bind `libsharptestbench_vpi`, and rewrote `src/SharpTestBench/NineState.cs` using pure MIT IEEE Std 1164 algebraic rules.
  - Replaced Python `cocotb_tools.runner` and adapter probing with pure-C# `NativeSimulatorAdapter.cs` and direct C++20 `verilator --cc --exe --build --vpi` invocation (`VerilatorBuildCommand.cs`).
  - Updated `src/SharpTestBench/SharpTestBench.csproj` and `PackageCommand.cs` to pure `MIT` licensing (removing all `third_party/*` and `native/upstream/*` pack assets), updated `.github/workflows/ci.yml`, `.github/workflows/windows-arm64.yml`, `README.md`, `CONTRIBUTING.md`, `docs/ALPHA.md`, and added end-to-end C++20 VPI verification in `tests/native/test_standalone_vpi.cpp`.
- **Complete API XMLDoc Cleanup (`STB-FLG-017`)**: Documented all 445 previously undocumented public APIs across all 22 files in `src/SharpTestBench/`, cleared `docs/api/csharp-undocumented.txt` to empty, removed `CS1591` from `WarningsNotAsErrors` in `src/Directory.Build.props` (now a hard compile error), and expanded `ValidationCommands.Documentation` to gate all 4 shipped libraries (`SharpTestBench`, `SharpTestBench.Generators`, `SharpTestBench.Protocols`, `SharpTestBench.TestingPlatform`).
- **Pillar 1 — Direct Verilator & VeloSim Backends (Zero-GPI / Zero-Python)**:
  - `native/direct/direct_core.hpp`, `native/direct/verilator_direct.hpp`, `native/direct/velosim_direct.hpp` (targeting `jeffadickson/VeloSim` `vsrtl::Model` + `VSCP` checkpoints and Verilator `V<Top>` + `VerilatedFstC` + `VerilatedSave`/`VerilatedRestore`), packed in `SharpTestBench.csproj`.
  - `src/SharpTestBench/DirectSimulation.cs` (`IDirectSimModel`, `DirectPort<W>`, `DirectSimSession`, `DirectSimStateBackend`, multi-core `RunParallelAsync`).
  - `tools/SharpTestBench.Tools/DirectCodegenCommand.cs` (`direct-codegen`) and `DirectBenchmarkCommand.cs` (`direct-benchmark`).
- **Pillar 2 — Native `Microsoft.Testing.Platform` (`dotnet test`) Adapter + RTL Port Source Generator + Templates**:
  - `src/SharpTestBench.TestingPlatform/` (`SharpTestBenchTestFramework`, `[DirectSimTest]`, `SharpTestBenchTestingExtensions`) + runnable MTP suite `tests/SharpTestBench.TestingPlatform.Tests/`.
  - `src/SharpTestBench.Generators/RtlPortGenerator.cs` (`STBGEN003`) parsing `.sv`, `.v`, `.vhd`, `.vhdl` `<AdditionalFiles>` into typed `<Module>Dut` handles and `DirectSimSession` binders.
  - `templates/sharptestbench-direct/` (`dotnet new sharptestbench`) and `docs/MIGRATING_FROM_COCOTB.md`.
- **Pillar 3 — Extended Protocol VIPs, FST Codec, Constraint Solver, NativeAOT DPI-C & Parallel RTL Fuzzer**:
  - `src/SharpTestBench.Protocols/`: `Axi4Full.cs` (Full AXI4 + `Axi4ProtocolChecker`), `SerialProtocols.cs` (SPI Modes 0–3, UART 8N1, I2C 7-bit), `TileLinkAndEthernet.cs` (TileLink-UL + Ethernet II CRC-32 FCS), `UvmLite.cs` (`TransactionDriver`, `OutOfOrderScoreboard`, `VirtualSequencer`), plus `VirtualProtocolClock` cancellation fix in `PortPins.cs`.
  - `tools/SharpTestBench.Tools/FstCodec.cs` (pure-C# GTKWave FST codec + unified `.vcd`/`.vcd.gz`/`.fst` `WaveReader` wired into `diff-sim` and `inspect`).
  - `src/SharpTestBench/ConstraintSolver.cs` (`ConstraintModel`), `DpiBridge.cs` + `native/direct/dpi_bridge.h` + `examples/NativeAotDpiModel/`, and `ParallelFuzzer.cs` (`ParallelRtlFuzzer`).
- **StrictDoc Update**: Added `docs/requirements/flagship.sdoc` (`STB-FLG-001`..`STB-FLG-018`), updated `docs/requirements/strictdoc_config.py`, `docs/requirements/README.md`, `docs/INNOVATIONS.md`, `docs/README.md`, and `CHANGELOG.md`.

Validation executed in this Linux VM (SDK 11.0.100 + runtime 10.0.15):
- `dotnet build SharpTestBench.slnx -c Release -p:RestoreLockedMode=true --disable-build-servers -m:2`: PASS (all 39 projects, **0 Warnings, 0 Errors**, `CS1591` enforced as hard error).
- `native-build` + `native-build-check`: PASS (built `build/libsharptestbench_host.so` + `build/libsharptestbench_vpi.so` with C++20 `-O3 -flto -Werror`; `PASS: 60 unmangled exports`; `ldd` confirms zero `libpython` / zero `libgpi` / zero `cocotb`).
- `tests/native/test_standalone_vpi.cpp`: `STANDALONE_ZERO_COCOTB_VPI_AND_HOST_OK`; `tests/native/test_direct_backends.cpp`: `DIRECT_VERILATOR_AND_VELOSIM_CPP20_OK`.
- `SharpTestBench.Tests`: **687/687 passed**; `SharpTestBench.Generators.Tests`: **31/31 passed**; `SharpTestBench.Tools.Tests` (all 9 updated/flagship suites including `LegacyBuildFailureTests`, `ParityFailureCoverageTests`, `FrameOrchestrationTests`, `ParityEnvironmentTests`, `AdapterPathTests`, `CompileParityTests`, `FstAndDirectCodegenTests`, `DiffAndInspectTests`, `DotNet11AuditRegressionTests`): **92/92 passed**.
- `SharpTestBench.TestingPlatform.Tests`: MTP `--list-tests` discovered 3 tests; MTP execution passed (`2 passed, 1 skipped, 0 failed`).
- `documentation --managed-only` (all 4 shipped libraries): PASS (`C# XML valid; 0 existing undocumented public members; 0 backlog entries resolved.`).
- `direct-benchmark --cycles 500000 --workers 4`: PASS (`VerifiedWorkerOutputs: [500000, 500000, 500000, 500000]`).
- `dotnet publish examples/NativeAotDpiModel/NativeAotDpiModel.csproj -c Release -r linux-x64`: PASS (`stb_dpi_alu_eval` & `stb_dpi_crc32_step` exported; `ldd` shows only `libc`/`libm`, zero `hostfxr`).
- StrictDoc file-relation audit: **172/172** `File` relations verified present; `docs/evidence` untouched; `git diff --check` clean.

Not executed in this VM: live Verilator/VeloSim/Icarus/GHDL/NVC simulator binaries, PowerShell/Pester checks, and `strictdoc export` HTML generation. Committed locally on `main` (not pushed). Optional follow-up in `jeffadickson/VeloSim` (not attached to this workspace): emit an `IDirectSimModel` shim in `RtlCSharpVpiEmitter.cs`, export a thin C ABI factory in `external_model.h`, and add native FST output alongside `openVcd`/`openVcdGz`.

## Repository audit, correctness fixes, and .NET 11.0.100 GA adoption (2026-11-20)

Base commit on `main` before this commit: `a592603`. This commit delivers the
user-approved fixes and .NET 11 / C# 15 adoption on `main` as a **local commit
only** (no push requested; GitHub workflows stay disabled and PR #62 untouched).

Production & tooling changes:
- **SDK & build hygiene**: Updated `global.json` and `tools/Endurance/dependencies.json`
  to `.NET 11.0.100` GA (verified SHA-512 checksums). Centralized `ImplicitUsings`,
  `Nullable`, `TreatWarningsAsErrors`, and `AnalysisLevel=10.0` in root
  `Directory.Build.props`, scoped `GenerateDocumentationFile` + `CS1591` tracking
  to `src/Directory.Build.props` (cutting clean build warnings from 2,161 to 890
  with 0 warnings across all 32 non-`src` projects), added `.editorconfig`
  (preserving `docs/evidence/**`), added the 5 previously excluded example
  projects to `SharpTestBench.slnx` (all 34 `.csproj` files included), deleted
  orphaned `examples/PriorityEncoder/packages.lock.json`, replaced
  `tools/Endurance/Endurance.slnx` with `tools/Endurance/Endurance.slnf`, and
  updated `.github/workflows/*.yml` (installing `10.0.x` runtime alongside
  `global.json` SDK 11.0.100, concurrency groups, timeouts, `--no-build`).
- **Core runtime & generator (`src/`)**: Multi-targeted `src/SharpTestBench` as
  `net10.0;net11.0` with `LangVersion=15` (keeping `SharpTestBench.Generators` on
  `netstandard2.0`). Fixed `Runtime` write-ordering (`OrderedDictionary<nint, ...>`),
  stale write clearing on immediate writes, empty `FlushWrites()` short-circuit,
  `ReleaseNativeResources()` `try/finally` around `cs_v1_clear_direct()`,
  `TriggerAwaiter` thread check via `runtime.IsSimulatorThread`, and
  `TestContext.StartJob<T>` `async void` escape. Removed `unsafe` from public
  `SignalReadBatch.Read(Span<uint>)`, fixed O(N^2) `HdlObject.Children()` with
  `HashSet`, cached `Width<W>.SignBit` and `EnumSignal<T>` `FrozenDictionary`,
  guarded `SimulationLog` UTF-16 surrogate pairs, empty `Coverage` `NaN`, and
  `Discovery` `width <= 0`, sliced `VectorText` spans for BCE, added .NET 11
  `Utf16.IsValid` fast path in `JunitReport`, and hardened `Bindings` /
  `BindingGenerator` (C# 15 `[with(StringComparer.Ordinal), ...]`, `this.@`
  qualification, `Width{w}` collision guard, contextual keyword rejection,
  `CS1591` pragma, `ArgumentNullException.ThrowIfNull(root)`).
- **Native C++20 (`native/abi.cpp`)**: Fixed `cs_bind_gpi()` stale-handle retry,
  added macOS `libgpi.dylib` fallback, and reported actual `gpi_path` on failure.
- **Runner (`net11.0` NativeAOT) & Tools (`net10.0`)**: Upgraded
  `tools/SharpTestBench.Runner` and `tests/RunnerValidation` to `net11.0` (updating
  all `net11.0` paths in Tools and `tests/Tooling/`). Adopted .NET 11
  `ProcessStartInfo.KillOnParentExit` (Windows), `Process.WaitForExitStatusAsync()`,
  `JsonSerializerOptions.GetTypeInfo<T>()`, `Utf8.IndexOfInvalidSubsequence`, and
  `-p:UseOptimizedPublish=true` for NativeAOT runner publishing. Hardened against
  .NET 11 breaking changes: fingerprinted/protected sibling
  `.runtimeconfig.dev.json`, enabled `DOTNET_EnableCrashReport=1` on Linux/macOS
  when minidumps are unset, neutralized `FORCE_COLOR` (`NO_COLOR=1`), and disabled
  MSBuild server in Endurance child runs. Fixed `BoundedCapture` `.ConfigureAwait(false)`
  awaits / `RedirectStandardError` check / `MemoryStream` disposal, `EnduranceCampaign`
  `Volatile` reads/writes for `artifactLimit`, `EnduranceExecution`
  `ObjectDisposedException` guard, `EnduranceCommand.Recover` exception handling,
  `CoverageCommand` `--targetargs` quoting, `Core.StrictJson.Write` durability,
  `Program` `--help` listing, and `Setup-Endurance.ps1` temp archive cleanup.
- **Docs & tests**: Updated `docs/LIBRARY_OPPORTUNITIES.md` (`LIB-01`, `LIB-05`,
  `LIB-09`, retaining minimal COFF reader in `NativeChecks.PeMachine` because
  `PEReader` rejects minimal 128-byte stubs). Added regression tests in
  `tests/SharpTestBench.Tests/AuditRegressionTests.cs` (4),
  `tests/SharpTestBench.Generators.Tests/AuditGeneratorTests.cs` (7), and
  `tests/SharpTestBench.Tools.Tests/DotNet11AuditRegressionTests.cs` (3).

Validation executed in this Linux container VM (SDK 11.0.100 + runtime 10.0.15):
- `dotnet build tools/Endurance/Endurance.slnf -c Release -p:RestoreLockedMode=true --disable-build-servers -m:1`: PASS (0 errors, 0 warnings).
- `dotnet build SharpTestBench.slnx -c Release -p:RestoreLockedMode=true --disable-build-servers -m:2`: PASS (all 34 projects built; `SharpTestBench` built for `net10.0` + `net11.0`).
- `dotnet publish tools/SharpTestBench.Runner/SharpTestBench.Runner.csproj -c Release -r linux-x64 --self-contained true -p:UseAppHost=true -p:PublishSingleFile=false -p:PublishAot=true -p:UseOptimizedPublish=true -p:IlcTreatWarningsAsErrors=true`: PASS (`--help` executed cleanly).
- `SharpTestBench.Tests`: **673/673 passed**; `SharpTestBench.Generators.Tests`: **24/24 passed**; `DotNet11AuditRegressionTests`: **3/3 passed**.
- `SharpTestBench.Tools.Tests` full run: **1,379/1,386 passed** (7 VM-only failures: 5 require `pwsh`, 2 hit container PID-1 `<defunct>` zombie-reaping in `finally` after passing all bounded-cleanup assertions).
- Python `tests/Tooling/` (43 non-cocotb suites + `test_windows_arm64.py`): **904/904 passed** (`test_windows_arm64.py`: 2/2 passed).
- Managed XMLDoc gate (`SharpTestBench.Tools.dll documentation --managed-only`): PASS (`445 existing undocumented public members; 2 backlog entries resolved`).
- Native C++20 build & C11 ABI check (`native-build` + `native-build-check`): PASS (`52 unmangled exports; C11 consumer links and runs against optimized C++20 host`).

Not executed in this VM (remaining verification on full Windows/Linux hosts):
- HDL simulator end-to-end suites (Icarus/Verilator/NVC/GHDL not installed).
- `tests/Tooling/test_legacy_cli_safety.py` (`cocotb` not installed) and PowerShell/Pester checks (`pwsh` not installed).
- Windows (`KillOnParentExit`, ARM64/x64 ReadyToRun, full `SharpTestBench.Tools.Tests`) and macOS (`libgpi.dylib`) host verification.
- Fresh four-assembly coverage, Stryker.NET, FsCheck, StrictDoc export, and runner benchmark comparisons; WP-03..WP-07 remain open.

## Library assessment follow-up (2026-10-26/27)

The user's follow-up requested library opportunities for both remaining work and
existing code, assigned to suitable packages. Read docs/LIBRARY_OPPORTUNITIES.md
and the added LIB-01..LIB-12 task mapping in docs/WORK_PACKAGES.md. This is a
source/primary-document assessment only: no dependency/version was added,
installed, upgraded or integrated, and no candidate build/AOT/runtime/license
qualification or new coverage is claimed. Existing software requirements and
accepted WP-01/WP-02 results remain unchanged.

WP-03 owns process-library equivalence (CliWrap), BCL/fake-clock time abstraction,
SharpFuzz and schema-validation pilots plus Git retention rules. Its first
correctness subtask probes Core.CommandRunner/BoundedCapture's remaining
sync-over-async caller-context pattern; this is an inspected risk, not an executed
new defect. WP-04 owns FsCheck/CLI parsing; WP-05 consumes stateful traffic and
retains CPython-compatible RNG and independent CRC semantics. WP-06 owns NuGet
package/version and PE metadata reader evaluations. WP-07 owns HTML DOM parsing,
complementary BenchmarkDotNet microbenchmarks and conditional Arrow/DuckDB data
analysis. Every task has a concrete adoption gate and an adopt/defer/retain decision;
there is no blanket rewrite authorization or assumption of library equivalence.

Primary sources were checked, twelve task definitions and their existing StrictDoc
IDs resolved, and local Markdown links/whitespace checked. This docs-only change
has no fresh build/test/coverage results; the previous section contains historical
execution for the preceding code candidate. Final review checks scope/compatibility
claims and task ownership, not independent execution. Update this prompt in the
same local documentation commit. Do not push; preserve unknown AGENTS.md, keep
CI disabled and PR62 untouched. Current code base before this documentation commit
is5f798ef on main. Latest personal rules prefer ripgrep for routine searching;
no text-tool installation/alias/default was changed.

## Completed WP-01 / WP-02 qualification (2026-10-26/27)

Read docs/WORK_PACKAGES.md, docs/development-history/work-packages-01-02-validation.md
and docs/evidence/work-packages-01-02/README.md. The user requested completion of
the first two packages; their stated Windows/Linux x64 gates passed. WP03–WP07
remain open, as do broader Active StrictDoc obligations. No200-iteration batch
was restarted. The source commit containing this prompt follows tested base
c70bc4c plus the recorded candidate source hashes/Git blob IDs. Inspect actual
Git history/status for its SHA and delivery; this task makes a verified LOCAL
commit only. The earlier Push request covered c70bc4c, not this new task.

Production fix: EnduranceProcess pipe read/write/flush awaits now use
ConfigureAwait(false), avoiding a dependency on a caller synchronization context
blocked by the synchronous facade. Two pre-fix cases failed with2/3 context posts;
both pass after. Normal xUnit3 and isolated xUnit2/VSTest Process mutation driver
share the same test source and exact production Process code. Stryker5.0.0 killed
both selected read/write boolean mutants on each OS;107 ignored and5 excluded
compile errors are not kills. Flush sensitivity and broader process mutation
coverage are not claimed. Existing six-guard endurance schemas/scope are unchanged.

StrictDoc0.30.4 source-detail relative links need the new opt-in
 tools/Check-RequirementsExport.ps1 after export (see requirements README).
Unknown/missing/escaping/linked targets reject before repair writes. Eleven new
Pester cases plus ten existing launcher cases passed on both OSes. Checker command
coverage80/81 (98.77%) each is not managed line/branch coverage. Final requirement
exports checked64 pages/3427 local file links after672 repairs; second checks
needed zero repairs. External URLs/fragments are outside that check. Both original
portable endurance hashes also matched. The established documentation system
and XMLDoc/StrictDoc source/test traces were preserved.

Fresh final inventories: Core669,Generators17,Tools1386,retained951.
Windows3008 passed/15 documented skips; Linux3023 passed/no skips. Coverage/subset
repetitions and Stryker controls are not additional unique cases. Accepted four-
assembly coverage: Windows7566/11565 lines,4688/8819 branches; Linux7567/11565,
4710/8819. Each coverage HTML tree checked266 pages/1102 local file links.
Generated C# stays in the denominator. Both OSes passed FsCheck3.6.0 three1000-case
properties (replay91557096206384) and2000 malformed regex inputs (seed20261024,
295 accepted/1705 rejected,zero observed timeouts). No failing randomized input
was observed or minimized. SDK10.0.402/pinned dependencies were reused; no wholesale
install. Initial2161 XMLDoc-heavy warnings remain debt despite a zero-warning
incremental final build. SDK/xUnit analyzers and PowerShell parser/StrictMode ran;
PSScriptAnalyzer was unavailable. See the report for exact commands and failures.

Actual publication: Windows/Linux x64 Tools are self-contained ReadyToRun with
CLR/JIT fallback, NOT NativeAOT. Linux x64 Runner is actual NativeAOT (native
compilation/ELF/linkage retained). Inventories verified before and after execution.
Published Tools doctor plus positive counter/DSP/CPU and DSP/CPU fault negatives
passed both runners. Linux AOT directly detected both faults; post-run checks bind
identities,seed17,status,markers and hashes. Simulation assemblies still require
hostfxr/CLR separately; this does not qualify PR62's independent backend.

Nine checked benchmark campaigns: seed17,one warmup,five repetitions,alternating
order,45 measured pairs/90 workload invocations plus18 warmup invocations. Linux
standalone total medians (counter/DSP/CPU) were389.722/422.561/438.151ms managed
and239.252/264.055/284.635ms AOT, in separate campaigns with their own legacy
comparators. Raw ranges/phases are in the portable JSON/report. Help is a startup
proxy; fixture/native builds are excluded; no general speedup or HDL/AOT instruction
coverage claim. Later Windows fixture preparation replaced earlier shared-host
binaries: original per-campaign hash checks passed but older bytes are not archived.
Portable records explicitly retain that limitation; Linux protected inputs still
matched at collection. Never call earlier inputs immutable or infer their bytes
from hashes. The first Windows coverage attempt failed four Git fixture cases and
was rejected; the controlled context bug is proven, but not every failure's exact
root cause. All final post-fix gates passed.

Windows checkout C:/dev/SharpTestBench and independent native Linux checkout
/home/jeffd/src/SharpTestBench keep outputs separate. Both candidate source blob
inventories matched across platforms before commit. Native checkout synchronization
must use audited owned-patch reversal and normal local fetch/fast-forward, preserving
unknown work and ignored outputs; verify actual HEAD/status. Unknown untracked
Windows AGENTS.md remains untouched/uncommitted. All12 CI workflows stay disabled;
PR62 stays open/draft/unmerged at0318a864d9b570f9ffbc4857e7365ec9ed6a4736. No hosted
job, result-branch upload, public package publication or new push was performed.

The latest replacement personal rules use C#/F# by default, PowerShell orchestration,
ripgrep for routine searches, real StrictDoc, scoped coverage, Stryker.NET, FsCheck,
seeded fuzz/negative checks, meaningful comments/XMLDoc and existing Sphinx. Do not
change text-tool installations/aliases silently. Preserve unknown work and source
pins. Final source/evidence/measurement review was a self-review; no independent
agent or external expert review/execution is claimed. All accepted findings are
recorded in the report. Update this prompt before every future source commit.

## Historical work-package planning follow-up (2026-10-26)

The current user requested remaining tasks grouped into meaningful full-testing
work packages and checked against the canonical development rules. Read
`docs/WORK_PACKAGES.md`: WP-01 baseline/evidence, WP-02 native comparisons,
WP-03 endurance lifecycle, WP-04 upstream/selection, WP-05 RTL/backend matrix,
WP-06 distribution/debugging, WP-07 consolidated acceptance. Each has explicit
prerequisites and a test gate; none is closed by planning. Existing stable
StrictDoc requirements remain Active, with bounded evidence distinguished from
parent closure. No new iteration quota or external results upload is authorized.
The user subsequently authorized committing and pushing this documentation slice.

Main and origin/main were inspected/fetched at bdb865e; unknown untracked
AGENTS.md is preserved. Its older shared-WSL-path suggestion is superseded by
the user's explicit separate native-checkout rule. Current guidance is the
user's canonical Development Rules supplied on 2026-10-26 plus applicable repo
guidance; use C#/F#/PowerShell, real StrictDoc, scoped coverage, Stryker.NET,
FsCheck, seeded fuzz/negative checks, current dependency research for additions,
XMLDoc and existing Sphinx, isolated outputs, honest source/run provenance.
Keep CI disabled and PR62 untouched. No new dependency was selected or added.

Fresh Windows SDK10.0.402 locked restore and Release full-solution build passed
with 2161 warnings and zero errors. Existing XMLDoc warning debt is explicitly
tracked by G1 rather than concealed. Core669 and Generators17 passed in fresh
execution. Full Tools suite completed:1384 total,1372 passed,12 Unix skips,zero failures.
StrictDoc0.30.4 export passed, including source pages, at
build/work-packages-strictdoc/html. Windows managed total:2058 passed/12 skips. This follow-up changes documentation only;
no fresh code coverage/mutation result is claimed, and old coverage remains
historical. Full dual-platform G1, fresh timings and longer-run/platform gates
are outstanding until their own execution records establish them.
Final read-through of all four changed documents and evidence claims completed;
no independent review is claimed. This commit contains the work-package plan,
navigation links and updated handoff only. Normal main push is authorized; verify
its outcome against origin/main after committing. Unknown AGENTS.md stays untracked.

## Historical endurance workflow handoff (2026-10-26)

The current task implemented and qualified the reproducible endurance workflow. Read docs/ENDURANCE.md, docs/development-history/endurance-validation-report.md and docs/evidence/endurance/README.md. Requirements STB-END-001..009 remain Active obligations with source/test/finite-evidence traceability, not blanket hours-long closure. Do not restart completed historical200-iteration batches. No hours-long run or recurring schedule was started.

Source milestones:41bdf3c2b0a0e642ddea63312015d3e47470a283 added the C#/PowerShell workflow;942e6033927c05197bfca4fd2195ace02dd94bec fixed full discovery capture and Linux detached command selection. The commit containing this prompt adds final portable evidence, complete bounded Review output and Git outcome diagnostics. All were committed on main. Delivery at commit creation is locally verified; normal push is the next authorized step for this completed task. Check git status/log and fetch origin to verify actual delivery of this commit; do not infer a successful push from authorization. Future tasks do not inherit blanket push permission.

Actual final baseline: Core669, Generators17, Tools1384 and951 retained contracts. Windows3006 passed/15 skips (12 Tools,3 retained); Linux3021 passed/no skips. Additional baseline/coverage repetitions are not extra unique tests. Final four-assembly coverage: Windows7566/11565 lines,4687/8819 branches; Linux7567/11565 lines,4711/8819 branches. Both completion summaries were validated. Generated code contributes to the denominator. These are not HDL, NativeAOT, complete CLI success/runtime-switch or whole-project mutation measurements.

Clean standalone source942e603 was qualified on Windows/Linux x64 using separate new checkouts and temporary local bare Git remotes. Both passed801 selected baseline cases plus StrictDoc, then explicit480-second campaigns with seed20261028,100 cases/property and200 malformed inputs/batch. Windows07c12b1935424420853bb64661b19fb7:30 batches/9000 property cases/6000 malformed inputs,480.115225seconds. Linux9abd3e68b4494cd09f659b422c11d8ea:51/15300/10200,480.1141971seconds. Both killed43 selected Stryker mutants,6 ignored;653 excluded include42 invalid outside selection. Six supplemental deletions were killed. No failing randomized counterexample was observed. Scoped Endurance coverage:739/849 lines on both,729/1072 Windows branches and730/1072 Linux. Full source snapshots stayed unchanged; logs were not truncated.

Result commits to local test remotes: Windowsbd634eb4f636853aee90ae90daded294c1fd66f3; Linux9211665cd6fcfd2c7aca5c3fa17e9e8bb55979c8. Each tree has exactly summary.json/checksums.json; source/main stayed unchanged. Passive review and import passed, with Imported=true and ImportReexecutedChecks=false on imported copies. Exact portable original blobs are committed under docs/evidence/endurance/{windows,linux}; never reformat them without updating provenance. Raw logs/binaries/corpora remain in ignored local build directories. No GitHub result branch was uploaded; final normal main push is separate.

Failed/partial attempts are retained honestly in the report: initial Linux full-solution snapshot child timeout (fixed focused campaign build graph), clean baseline discovery truncation (fixed separate16MiB structured cap), one Linux mutant timeout under concurrent load (failed result retained; quieter same-source retry passed), and five Windows Git fixture failures during overlapping validation (serial1384-case rerun passed). Do not count these as successful runs or claim their exact root cause was proven. Serialize heavy coverage/baseline qualification on this16GiB machine. Campaign orchestration itself executes one child at a time and uses a checkout lease.

Ten Pester cases passed on Windows and Linux, including real detached launch, linked Stop protection, preserved logs and large responses. Existing Pester3.4.0 on Linux needed TEMP set to the native temp path and warned of partial OS metadata. Actual full Review wrapper returned185980 complete bytes. Peer/deep agent source/evidence reviews found and prompted fixes; final review found no source discrepancy and requested stale pending wording be updated, which this handoff/report does. Reviews are source/evidence inspection, not external experts or independent execution attestations.

Dependencies: SDK10.0.402 remains pinned. Windows system SDK is now10.0.403; reuse the profile-derived .dotnet installation containing402, setting DOTNET_ROOT/CS_DOTNET_ROOT/PATH. Setup discovers symlinked Linux SDKs, existing Python3.12 and StrictDoc0.30.4, and pins Stryker.NET5.0.0/FsCheck3.6.0/Coverlet10.1.0. ReportGenerator5.5.11 remains pinned. Linux fresh hash-locked isolated StrictDoc installation passed; working SDK/Python were reused. Fresh SDK download/extraction, fresh Windows StrictDoc install, Debian12, ARM64, terminal-disconnect survival and hours-long stability remain unexecuted paths. No new native publication/simulation/benchmark was performed. Full Tools remains ReadyToRun with bundled CLR/JIT, not NativeAOT; standalone Runner distinctions remain unchanged.

Keep all12 workflows disabled and PR62 open/draft/unmerged/untouched at0318a864d9b570f9ffbc4857e7365ec9ed6a4736. Preserve unknown untracked Windows AGENTS.md. Linux main was safely fast-forwarded to942e603 after reversing only this task's audited temporary patches; no reset or unknown work deletion occurred. After final main push, fetch normally and fast-forward it to the delivered commit. Windows/Linux bin/obj/build remain separate. Derive paths locally; no Dell share, ZIP or WSL import is needed.

Before every source-development commit, update this prompt and include it. Automated data-only result commits are the explicit exception and contain only their allowlisted JSON/checksums. For a local run, check the checkout directory then invoke tools/Endurance.ps1 with an explicit short Duration during development; default is05:00:00. For one-command dedicated execution use tools/Remote-Endurance.ps1 with a non-existing Workspace under a checked existing parent. See docs/ENDURANCE.md for complete commands, setup/auth prerequisites, replay, stop/recovery, passive fetch/review/import and checked cleanup.

## Start here

Portable evidence JSON is marked `-text` in .gitattributes so Git must preserve
the exact checksum-bound Windows/Linux newlines. Do not normalize those blobs.

Continue on main. Preserve unknown local changes; fetch normally and inspect newer commits. Never hard-reset, clean unknown files, or force-push. Use this checkout as the complete handoff: no earlier chat, Dell share, ZIP or WSL import is needed.

Read README.md, CONTRIBUTING.md, docs/README.md, docs/handoff/README.md and docs/development-history/README.md. Then read docs/development-history/selection200-report.md, its final independent source/evidence reviews, and the checkpoint200 records linked there. Older round8 reports are historical; f19e028 already implemented production Runner contract coverage and persisted generated source pages.

In VS Code, open this checkout folder and SharpTestBench.slnx. Give the coding agent this file as its starting prompt. Use PowerShell for Windows work, or open the WSL-native checkout in a WSL window for Linux work. Keep Windows and Linux bin/obj/build outputs independent. Derive paths on the current machine rather than assuming historical paths work.

## Current state and delivery

- Historical completed code batch: selection200, ending at e42a93257a03844e2b8c4a169a60ebd524955d4f on main. Checkpoint commits are fc72b30, d58b0ac, 348b178 and e42a932. The commit containing this prompt is the subsequent handoff/process update, not another engineering iteration.
- Completed units: 70 managed acceptance contracts, 30 pinned export decisions, 70 native protocol contracts and 30 actual paired selection/failure recipes. Seventeen corrective facts are outside that count. Do not recount this or earlier 200-unit batches as new work or call them 200 features.
- The user authorized a normal GitHub push of the completed batch and this handoff. Verify git status, log and origin/main to determine actual delivery; authorization alone is not evidence a push succeeded.
- On this OptiPlex, the Windows checkout is C:/dev/SharpTestBench and the independent Ubuntu-24.04 checkout is /home/jeffd/src/SharpTestBench. These are local reference paths, not portable configuration. The untracked Windows AGENTS.md belongs to the user: preserve it; do not stage, delete or copy it without instruction.
- All twelve GitHub workflows must remain administratively disabled. Do not dispatch hosted jobs. PR #62 must stay open/draft/unmerged/untouched at head 0318a864d9b570f9ffbc4857e7365ec9ed6a4736.

## Validated results — not a new-session baseline

Final selection200 validation on 2026-10-24 used the recorded post-review sources preceding e42a932. Windows: 2,891 passed plus 15 Unix-only skips; Linux: 2,906 passed without skips. Managed inventories were Core669, Generators17 and Tools1269, plus951 retained contracts; Linux used make test. Five retained actual Icarus suites and the new70 protocol contracts/30 recipes passed through both front ends on each OS. The cadence record explicitly retains a Linux checkpoint30 short-regex-budget failure corrected before checkpoint40.

Four-production-assembly coverage: Windows6943/10848 lines (64.0026%),3995/7737 branches (51.6350%); Linux6944/10848 lines (64.0118%),4016/7737 branches (51.9064%). Generated code contributes to the denominator. Both reports checked169 persisted source files,43 generated files,241 HTML pages and1002 local links. Existing Runner coverage/generated-source presentation was validated, not reimplemented. HDL line/branch coverage, NativeAOT instructions, complete CLI/runtime-switch execution and instrumented execution of the new selection-ci orchestration remain unmeasured; pure evidence helpers have unit coverage.

Both OS runs passed three1000-case FsCheck properties (replay91557096206384),2000 malformed regex inputs (seed20261024;295 accepted/1705 rejected;zero observed permitted timeouts), two unchanged production controls and twelve targeted C# mutants. A separate RTL bubble mutant was caught by the exact throughput assertion through both runners; its unchanged controls passed. No failing randomized counterexample exists to minimize. See the adversarial record for scope and hashes.

Published Windows x64 ReadyToRun Tools and Linux x64 ReadyToRun Tools passed70 protocol contracts and30 recipes. Published Linux x64 NativeAOT Runner passed30 recipes. Full Tools uses bundled CLR/JIT fallback, NOT NativeAOT. Simulator test assemblies still load hostfxr/CLR in a separate process. Six supported RID plans do not certify six executed platforms.

Final source review found a premature-completion-evidence qualification gap. It was fixed with RunId-bound rejection/failed-run checks and three regression facts; rereview and actual reruns passed. Final independent evidence review found no actionable inconsistencies. Four broader StrictDoc parent obligations remain open, as do14 literal exports, other/dynamic exposures and the explicitly unmeasured scope.

## Environment and workflow

Reuse working dependencies before installing anything. global.json selects .NET SDK10.0.402; Python3.12, Git, Make, C++20, CMake, PowerShell, Icarus and Linux AOT prerequisites were working. Derive CS_PYTHON, CS_DOTNET_ROOT and DOTNET_ROOT locally; read docs/ALPHA.md and run the C# doctor after selecting the environment. Do not reinstall tools wholesale. Check optional simulator/debugger prerequisites only when needed.

Development adapters are pinned by third_party/UPSTREAM.json to cocotb5fa952e92c46fd9cb58f55a8655312a4bf02e7de. Released-reference tests require a SEPARATE cocotb2.1.0 environment. Never replace the development environment with that release. Production helper orchestration remains C#; independent Python oracles/RPC tests and narrow upstream adapters intentionally remain.

Use C# or F# for automation by default, PowerShell/native cmdlets for shell/file operations, meaningful comments, and stable StrictDoc IDs with implementation/verification traceability. Collect line and branch coverage for code changes, identify unmeasured scope, and retain relevant negative/malformed, seeded property/fuzz and mutation evidence. Coverage alone is not proof of correctness.

For a newly authorized engineering batch, retain the cadence: build/all three managed suites every10 units; independent review every15; full local validation and verified local commits every50; final independent deep review before the final commit. Run coverage serially with builds/tests in each checkout. Do not manufacture iteration claims. Push only within the user's current authorization. Update this prompt before each commit, including milestone and final commits.

## Historical next-work list (superseded by the completed packages above)

1. Establish a fresh locked Release baseline for the actual source/session and reuse the correct environments. The results above describe the completed batch, not fresh results for later edits.
2. Continue bounded StrictDoc requirements and dual-runner parity/failure coverage; use docs/OPEN_WORK.md and the final requirement assessment to choose concrete gaps. Preserve evidence schemas and required-pass rejection of skipped cases. Keep the three locally authored CRC/arbiter/register-bank Verilog fixtures and independent oracles meaningful.
3. The benchmark harness and its validation tests are already implemented and included in testing. The user asked how benchmarking of the new native implementation is coming. Functional native qualification passed, but selection200 did NOT collect a fresh timed native-versus-managed performance comparison. Do not claim a speedup from publication, AOT, code coverage or total validation duration. Run the existing C# runner-benchmark commands documented in docs/RUNNER_BENCHMARKS.md; do not treat the harness as missing. Use matched workloads, identical seeds/inputs and tool versions, separate build/startup/simulation timing, warmup/repeats and retained distributions. Label Linux NativeAOT Runner, managed Runner and ReadyToRun Tools accurately. Fresh measurements are a next priority, not a completed result or permission to change CI/PR state. The documented managed command is runner-benchmark --fixture counter --seed 17 --repeats 5 --warmups 1; add --runner-directory pointing to the verified published Linux NativeAOT Runner directory for a separate AOT report. Counter/DSP/CPU fixtures are supported.
4. Before the next commit, replace this section with actual changes, tests, review findings, remaining work and push state. Keep the handoff sufficient for another chat or VS Code session.
