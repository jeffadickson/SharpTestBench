using System.Runtime.InteropServices;
using SharpTestBench;

namespace NativeAotCounter;

/// <summary>Direct NativeAOT simulation entry point requiring no hostfxr or CoreCLR hosting.</summary>
public static class Entry
{
    static readonly DirectAotTest[] Suite =
    [
        new("ResetAndCount", "NativeAotCounter.Entry.ResetAndCount", ResetAndCountAsync, TimeoutSteps: 100_000)
    ];

    /// <summary>Exported C entry point invoked directly by cocotb's GPI bootstrap without hostfxr.</summary>
    [UnmanagedCallersOnly(EntryPoint = "sharptestbench_initialize")]
    public static int Initialize() => DirectAotHost.Initialize("NativeAotCounter", Suite);

    static async Task ResetAndCountAsync(TestContext ctx)
    {
        var clk = ctx.Dut.Child("clk").Signal<W1>();
        var rst = ctx.Dut.Child("rst").Signal<W1>();
        var count = ctx.Dut.Child("count").Unsigned<W8>();

        var clockJob = ctx.StartSoon(new SimClock(clk, period: 10).Run, "clk");
        rst.Write(new UInt<W1>(1));
        await Triggers.ClockCycles(clk, 2);
        rst.Write(new UInt<W1>(0));
        await Triggers.ClockCycles(clk, 4);
        await Triggers.ReadOnly();
        if (count.Read().Value != 4)
            throw new InvalidOperationException($"Expected count=4, observed {count.Read().Value}");
        clockJob.Cancel();
    }
}
