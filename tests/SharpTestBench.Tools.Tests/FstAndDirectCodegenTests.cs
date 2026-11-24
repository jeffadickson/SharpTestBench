using System.IO.Compression;
using System.Text;
using SharpTestBench.Tools;
using Xunit;

public sealed class FstAndDirectCodegenTests
{
    [Fact]
    public void FstCodecRoundTripsFourStateSignalsAndCrossFormatDiffDetectsXOptimism()
    {
        string dir = Path.Combine(Path.GetTempPath(), "stb-fst-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            const string vcdIcarus = """
                $timescale 1ns $end
                $scope module top $end
                $var wire 1 ! clk $end
                $var reg 8 " data $end
                $upscope $end
                $enddefinitions $end
                #0
                0!
                bxxxxxxxx "
                #5
                1!
                b10100101 "
                #10
                0!
                bzzzz1111 "
                """;

            const string vcdVerilator = """
                $timescale 1ns $end
                $scope module top $end
                $var wire 1 ! clk $end
                $var reg 8 " data $end
                $upscope $end
                $enddefinitions $end
                #0
                0!
                b00000000 "
                #5
                1!
                b10100101 "
                #10
                0!
                bzzzz1111 "
                """;

            string icarusVcdPath = Path.Combine(dir, "icarus.vcd");
            string icarusGzPath = Path.Combine(dir, "velosim.vcd.gz");
            string verilatorFstPath = Path.Combine(dir, "verilator.fst");
            string icarusFstPath = Path.Combine(dir, "icarus.fst");

            File.WriteAllText(icarusVcdPath, vcdIcarus);
            using (var fs = File.Create(icarusGzPath))
            using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
            using (var sw = new StreamWriter(gz, Encoding.UTF8))
                sw.Write(vcdIcarus);

            var icarusWave = VcdParser.Parse(vcdIcarus);
            var verilatorWave = VcdParser.Parse(vcdVerilator);
            FstCodec.Write(icarusFstPath, icarusWave);
            FstCodec.Write(verilatorFstPath, verilatorWave);

            Assert.True(FstCodec.IsFstFile(verilatorFstPath));

            // Roundtrip FST vs original VCD must have zero mismatches!
            var roundtripped = WaveReader.ParseFile(icarusFstPath);
            var selfDiff = VcdParser.Compare(icarusVcdPath, icarusWave, icarusFstPath, roundtripped);
            Assert.False(selfDiff.Divergent);
            Assert.Equal(0, selfDiff.TotalMismatches);
            Assert.Equal(2, selfDiff.SharedSignals);

            // VeloSim .vcd.gz vs .fst roundtrip must also match cleanly!
            var gzWave = WaveReader.ParseFile(icarusGzPath);
            var gzDiff = VcdParser.Compare(icarusGzPath, gzWave, icarusFstPath, roundtripped);
            Assert.False(gzDiff.Divergent);

            // Cross-format diff: Icarus .vcd vs Verilator .fst catches X-optimism at t=0!
            var ctx = new ToolContext(ToolContext.FindRoot());
            var ex = Assert.Throws<InvalidDataException>(() =>
                DiffSimCommand.Execute(ctx, ["--left", icarusVcdPath, "--right", verilatorFstPath]));
            Assert.Contains("X-optimism mismatch", ex.Message, StringComparison.Ordinal);

            // InspectCommand reads .fst directly and produces offline HTML timeline!
            string htmlPath = Path.Combine(dir, "fst-timeline.html");
            InspectCommand.Execute(ctx, ["--output", htmlPath, "--vcd", icarusFstPath, "--compare-vcd", verilatorFstPath]);
            string html = File.ReadAllText(htmlPath);
            Assert.Contains("top.data", html, StringComparison.Ordinal);
            Assert.Contains("X-optimism", html, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void DirectCodegenEmitsVerilatorAndVeloSimCppHarnesses()
    {
        string dir = Path.Combine(Path.GetTempPath(), "stb-codegen-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string rtl = Path.Combine(dir, "counter.sv");
            File.WriteAllText(rtl, """
                module counter #(parameter W = 16) (
                    input logic clk,
                    input logic rst,
                    output logic [W-1:0] count
                );
                endmodule
                """);

            string verCpp = Path.Combine(dir, "Vcounter_direct.cpp");
            string veloCpp = Path.Combine(dir, "Vcounter_velosim.cpp");
            var ctx = new ToolContext(ToolContext.FindRoot());

            DirectCodegenCommand.Execute(ctx, ["--backend", "verilator", "--rtl", rtl, "--output", verCpp, "--trace-fst"]);
            DirectCodegenCommand.Execute(ctx, ["--backend", "velosim", "--rtl", rtl, "--output", veloCpp]);

            string verText = File.ReadAllText(verCpp);
            Assert.Contains("verilator_direct.hpp", verText, StringComparison.Ordinal);
            Assert.Contains("verilated_fst_c.h", verText, StringComparison.Ordinal);
            Assert.Contains("bind_u16(\"count\"", verText, StringComparison.Ordinal);
            Assert.Contains("VerilatedSave", verText, StringComparison.Ordinal);

            string veloText = File.ReadAllText(veloCpp);
            Assert.Contains("velosim_direct.hpp", veloText, StringComparison.Ordinal);
            Assert.Contains("VeloSimDirectBackend<Vcounter>", veloText, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
