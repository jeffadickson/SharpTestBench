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
| Protocol VIPs | `cocotbext-axi`, `cocotbext-eth`, etc. | Built-in `SharpTestBench.Protocols` (AXI4 Full, AXI4-Lite, AXI-Stream, APB, Wishbone, TileLink-UL, SPI, UART, I2C, Ethernet CRC-32) |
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
