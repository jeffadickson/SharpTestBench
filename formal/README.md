# Formal Verification (Dafny + Lean 4)

`SharpTestBench.Protocols` uses a **verified functional core, thin C# async shell** architecture:
pure deterministic state machines, bitfield codecs, CRCs, address-space math, switch/BAR routing, and coherence transitions are authored and proven in **Dafny** (`formal/dafny/`) and **Lean 4** (`formal/lean/`), compiled to `internal` C# kernels (`src/SharpTestBench.Protocols/Verified/`), and wrapped behind the public `SharpTestBench.Protocols` APIs with zero external NuGet dependencies (`-p:RestoreLockedMode=true`).

## Zero-NuGet Runtime Integration Strategy

- `formal/scripts/translate_dafny.ps1` rejects `{:verify false}` and `assume` statements, verifies every `.dfy` module plus `VerifiedKernels.dfy`, invokes `dafny translate cs` without emitting `--include-runtime`, strips assembly source attributes, rewrites generated top-level `public` classes/interfaces/structs/enums (including `abstract`/`sealed`/`static`/`partial` modifiers) to `internal`, and writes `src/SharpTestBench.Protocols/Verified/VerifiedKernels.g.cs`.
- `src/SharpTestBench.Protocols/Verified/DafnyRuntimeShim.cs` supplies a minimal self-contained `internal` MIT runtime shim (`Dafny.Sequence<T>`, `Dafny.Helpers`, `_System._ITuple2` / `Tuple2`) so zero external `DafnyRuntime` NuGet packages are referenced and no generated Dafny types leak into the public API.

## Pinned Toolchain Versions

| Tool | Pinned Version | Location / Invocation |
|---|---|---|
| **Dafny** | `4.11.0+fcb2042d6d043a2634f0854338c08feeaaaf4ae2` | `dotnet "$env:USERPROFILE\.nuget\packages\dafny\4.11.0\tools\net8.0\any\Dafny.dll"` (or `dafny` on `PATH`) |
| **Z3** | `5.5.0` (64-bit) | `"$env:USERPROFILE\scoop\shims\z3.exe"` (passed via `--solver-path`) |
| **Elan** | `4.5.0` | `"$env:USERPROFILE\.elan\bin\elan.exe"` |
| **Lean 4** | `leanprover/lean4:v4.36.0` | `"$env:USERPROFILE\.elan\bin\lean.exe"` |
| **Lake** | `5.0.0-src+611c117` | `"$env:USERPROFILE\.elan\bin\lake.exe"` |

## Verified Modules & Proved Properties

| Module | Dafny Kernel | Lean 4 Proofs | C# Wrapper Target(s) | Core Proved Properties |
|---|---|---|---|---|
| **AddressSpace** | `AddressSpaceCore.dfy` | `AddressSpace.lean` | `AddressSpace.cs` (`AddressSpace`, `MemoryWindow`, `MemoryPool`) | Non-overlapping sorted regions, overflow-free `MemoryWindow` translation, complete ordered `[addr, addr + len)` slice splitting, aligned/bounded/pairwise-disjoint `MemoryPool` blocks without double-free or `>= 2^63` wrap |
| **JTAG TAP** | `JtagTapCore.dfy` | `JtagTap.lean` | `Extra/DebugAndMemory.cs` (`JtagTapTransitions`) | Total 16-state IEEE 1149.1 transition table, <= 5 `TMS=1` reset reachability from every state, all 16x16 BFS shortest paths reach target |
| **HyperBus CA** | `HyperBusCaCore.dfy` | `HyperBusCa.lean` | `Extra/DebugAndMemory.cs` (`HyperBusMaster`, `HyperBusSlave`) | 48-bit CA pack/unpack bijective round-trip (`bv_decide` in Lean 4) preserving R/W, address space, burst type, upper `[44:16]` and lower `[2:0]` address bits |
| **AXI4** | `Axi4Core.dfy` | `Axi4.lean` | `Axi4Full.cs`, `AxiExtended.cs` | `FIXED`/`INCR`/`WRAP` beat addressing, power-of-2 `WRAP` boundary containment, 4 KB boundary crossing predicate soundness, narrow-transfer byte-strobe lane alignment |
| **PCIe** | `PcieCore.dfy` | `Pcie.lean` | `Pcie/PcieTypes.cs`, `PcieConfigSpace.cs`, `PcieCore.cs` | 3DW/4DW TLP header pack/unpack round-trip (`bv_decide`), byte-enable/DW-length `ComputeByteCount`, payload & completion splitting (`<= MPS`, no 4 KB crossing, sum preserved), IEEE ECRC-32 equivalence, Type 0/1 config routing (`SecondaryBus == 0` UR rejection, sec/sub containment), 1 MB mem / 4 KB IO bridge alignment |
| **TileLink-C** | `TileLinkCCore.dfy` | `TileLinkC.lean` | `Extra/TileLinkExtended.cs` (`TileLinkCMaster`, `TileLinkCSlave`) | Permission lattice (`Nothing < Branch < Tip`), SWMR coherence safety invariant preserved across Acquire/Probe/Release/Grant/GrantAck, no-stuck-grant progress |
| **XGMII DIC** | `XgmiiDicCore.dfy` | `XgmiiDic.lean` | `Ethernet/EthInterfaces.cs` (`XgmiiSource`) | Deficit Idle Count invariant (`DIC in [0..3]`) per frame and inductive token conservation proving long-run average IFG >= 12 bytes |
| **CAN / CAN-FD** | `CanCore.dfy` | `Can.lean` | `Extra/DebugAndMemory.cs` (`CanFrame`) | 5-identical-bit stuffing/de-stuffing round-trip (including exact trailing 5-run boundary) + CRC-15, FD CRC-17, and FD CRC-21 equivalence |
| **USB 2.0** | `UsbCore.dfy` | `Usb.lean` | `Extra/DebugAndMemory.cs` (`UsbPacket`) | CRC-5 & CRC-16 equivalence + 6-ones bit-stuffed NRZI encode/decode round-trip (including trailing 6-ones boundary) |

## Verification & Differential Oracle Commands

Verify all Dafny modules and regenerate `src/SharpTestBench.Protocols/Verified/VerifiedKernels.g.cs`:
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File formal/scripts/translate_dafny.ps1
```

Build and kernel-check all Lean 4 proofs + differential test oracle (`stb_oracle`):
```powershell
Push-Location formal/lean
& "$env:USERPROFILE\.elan\bin\lake.exe" build
& "$env:USERPROFILE\.elan\bin\lake.exe" env lean SharpTestBenchFormal/AxiomAudit.lean
Pop-Location
```

Run the C# build and unit/differential test suite (which invokes `stb_oracle.exe` across all 9 domains in `tests/SharpTestBench.Tests/FormalDifferentialTests.cs`):
```powershell
dotnet build SharpTestBench.slnx -c Release -p:RestoreLockedMode=true --disable-build-servers -m:2
dotnet run --project tests/SharpTestBench.Tests -c Release --no-build
```
