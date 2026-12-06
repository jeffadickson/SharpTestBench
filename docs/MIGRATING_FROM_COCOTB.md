# Migrating from cocotb to SharpTestBench in 10 Minutes

SharpTestBench replaces Python runtime-checked coroutines with compile-time width/signedness-checked C# 15, native C++20 direct backends (Verilator & VeloSim), and built-in `dotnet test` integration.

## Side-by-Side Cheatsheet

| Concept | cocotb (Python) | SharpTestBench (C#) |
|---|---|---|
| Test declaration | `@cocotb.test()` | `[SimTest]` (GPI) or `[DirectSimTest]` (`dotnet test` / MTP) |
| Clock driver | `cocotb.start_soon(Clock(dut.clk, 10, "ns").start())` | `ctx.StartSoon(new SimClock(clk, 10).Run)` or `session.TickClock(clk)` |
| Wait for rising edge | `await RisingEdge(dut.clk)` | `await Triggers.RisingEdge(clk)` |
| Wait for settled outputs | `await ReadOnly()` | `await Triggers.ReadOnly()` |
| Width-safe signal write | `dut.data.value = 42` *(runtime silent truncation)* | `data.Write(new UInt<W8>(42))` *(compile-time width & overflow check)* |
| Signed signal | `dut.acc.value.signed_integer` | `acc.Read()` returning `SInt<W16>` |
| Constrained random | External Python package | Built-in `ConstraintModel` + `CoverageGuidedGenerator<T>` |
| Failure shrinking | Manual | Built-in `SequenceShrinker.ShrinkAsync` + `ParallelRtlFuzzer` |
| Protocol VIPs | `cocotbext-axi`, `cocotbext-pcie`, `cocotbext-eth`, `cocotbext-uart`, `cocotbext-i2c` | Built-in `SharpTestBench.Protocols` (`AddressSpace`, pipelined AXI4/3/Lite/Stream, PCIe RC/Switch/EP/US+/S10/P-Tile, MII/GMII/RGMII/XGMII/MAC/PTP/MDIO, UART/I2C/SPI/QSPI, APB/Wishbone B4/TileLink-UH/C/AHB/Avalon, JTAG/CAN-FD/USB UTMI/SRAM/SDRAM/DDR/HyperBus) |
| Register models | External PeakRDL plugin | Built-in Roslyn `.rdl` / `.ipxact.xml` generator (`RegisterAndStructGenerator`) |
| Typed DUT handles | Dynamic attribute lookup | Built-in Roslyn `.sv` / `.v` / `.vhd` generator (`RtlPortGenerator`) |
| Waveform diff & inspect | External GTKWave + scripts | Built-in `diff-sim` (`.vcd`/`.vcd.gz`/`.fst` X-optimism detector) & `inspect` (offline HTML5 Canvas viewer) |
| Parallel multi-core fuzzing | Blocked by Python GIL + global VPI | `DirectSimSession.RunParallelAsync` + `ParallelRtlFuzzer` across all CPU cores |

## Before (cocotb)

```python
@cocotb.test()
async def test_counter(dut):
    cocotb.start_soon(Clock(dut.clk, 10, units="ns").start())
    dut.rst.value = 1
    await RisingEdge(dut.clk)
    dut.rst.value = 0
    dut.en.value = 1
    for _ in range(5):
        await RisingEdge(dut.clk)
    await ReadOnly()
    assert int(dut.count.value) == 5
```

## After (SharpTestBench — GPI or Direct Verilator / VeloSim)

```csharp
[DirectSimTest(Backend = "velosim-direct", Seed = 1)]
public static void TestCounter(DirectSimTestContext ctx)
{
    using var session = ctx.OpenSession(new MyVeloSimCounter());
    var dut = CounterDut.BindDirect(session); // Auto-generated from rtl/counter.sv!

    dut.Rst.Write(new UInt<CounterDut.Width1>(1));
    session.TickClock(dut.Clk);
    dut.Rst.Write(new UInt<CounterDut.Width1>(0));
    dut.En.Write(new UInt<CounterDut.Width1>(1));
    session.RunCycles(dut.Clk, 5);

    if (dut.Count.ReadUInt().Value != 5)
        throw new InvalidOperationException($"Expected 5, got {dut.Count.ReadUInt().Value}");
}
```

## Quick Start with Templates

```sh
dotnet new install templates/sharptestbench-direct
dotnet new sharptestbench -n MyUartBench
cd MyUartBench
dotnet run -- --list-tests
dotnet run
```

## `cocotbext-*` & SoC/Debug/Memory VIP Mapping

| Python (`cocotbext-*`) | `SharpTestBench.Protocols` (C#) | Highlights |
|---|---|---|
| `cocotbext-axi` (`AxiBus`, `AxiMaster`, `AxiRam`, `AxiLiteMaster`, `AxiLiteRam`, `AxiStreamSource`/`Sink`, `AddressSpace`) | `Axi4Bus`/`Axi4PipelinedMaster`/`Axi4Ram`, `Axi3Master`/`Axi3Ram`, `AxiLiteBus`/`AxiLitePipelinedMaster`/`AxiLiteRam`/`AxiLiteMonitor`, `AxiStreamBus`/`AxiStreamSource`/`AxiStreamSink`/`AxiStreamMonitor`/`AxiStreamFrame`, `AddressSpace`/`SparseMemoryRegion`/`PeripheralRegion`/`MemoryPool` | Arbitrary bus widths (8–4096b), pipelined outstanding transactions, `FromPrefix` VPI & `DirectSimSession` auto-wiring, protocol checkers |
| `cocotbext-pcie` (`RootComplex`, `Switch`, `Device`/`Endpoint`, `USPlusPcieDevice`, `S10PcieDevice`/`PTilePcieDevice`) | `Tlp`/ECRC, `PcieConfigSpace`, `PcieRootComplex`, `PcieSwitch`, `PcieEndpoint`/`PcieDevice`, `UltraScalePlusPcieDevice`, `Stratix10PcieDevice`, `PTilePcieDevice` | Gen1–5 TLP framing, BAR/bridge windows, DMA, peer-to-peer routing, MSI/MSI-X, Xilinx RQ/RC/CQ/CC, Intel Avalon-ST H-Tile/P-Tile |
| `cocotbext-eth` (`MiiPhy`, `GmiiPhy`, `RgmiiPhy`, `XgmiiSource`/`Sink`, `PtpClock`, `MdioPhy`) | `EthFrame`, `MiiSource`/`MiiSink`/`MiiPhy`, `GmiiSource`/`GmiiSink`/`GmiiPhy`, `RgmiiSource`/`RgmiiSink`/`RgmiiPhy`, `XgmiiSource`/`XgmiiSink`, `EthMac`, `PtpClock`, `MdioMaster`/`MdioSlave`/`MdioPhy` | MII mode under GMII, DDR & SDR RGMII, 32/64-bit XGMII DIC/IFG, IEEE 1588 PTP timestamps, Clause 22 & 45 MDIO |
| `cocotbext-uart` & `cocotbext-i2c` | `UartSource`/`UartSink`/`UartTransceiver`/`UartConfig`, `I2cMaster`/`I2cDevice`/`I2cMemory`, `SpiMaster`/`SpiSlave`, `QspiMaster`/`QspiFlashSlave` | 5–9 data bits, parity, break detection; 7/10-bit I2C, repeated START, clock stretching; QSPI 1/2/4-line JEDEC flash |
| Wishbone, APB, TileLink, AHB, Avalon, Debug & Memory | `ApbMaster`/`ApbSlave`/`ApbMonitor`, `WishboneMaster`/`WishboneSlave` (B4 pipelined), `TileLinkMaster`/`TileLinkUHMaster`/`TileLinkCMaster`, `AhbMaster`/`AhbRam`/`AhbMonitor`, `AvalonMmMaster`/`AvalonMmRam`, `AvalonStSource`/`AvalonStSink`, `JtagMaster`/`JtagTapSlave`, `CanTransceiver`, `UsbUtmiHost`/`UsbUtmiDevice`, `SramModel`, `SdramModel`, `DdrMemoryModel`, `HyperBusMaster`/`HyperBusSlave` | Both `[SimTest]` live VPI (`SignalProtocolClock` + `FromPrefix`) and high-speed `[DirectSimTest]` (`DirectPinResolver`) |

### Auto-Wiring with `FromPrefix` (Live VPI or `DirectSimSession`)

```csharp
var clock = new SignalProtocolClock(clk, ctx.Runtime);
var bus = AxiLiteBus.FromPrefix(ctx.Dut, clock, prefix: "", reset: new SignalBitPin(rstN), resetActiveHigh: false);
using var master = new AxiLitePipelinedMaster(bus);
await master.InitWrite(0x10, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF });
var rd = await master.InitRead(0x10, 4);
```
