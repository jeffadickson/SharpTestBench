using System.Text.Json;
using SharpTestBench.Tools;
using Xunit;

public sealed class DiffAndInspectTests
{
    const string FourStateVcd = """
        $timescale 1ns $end
        $scope module top $end
        $var wire 1 ! clk $end
        $var reg 8 " data $end
        $upscope $end
        $enddefinitions $end
        #0
        0!
        bxxxxxxxx "
        #10
        1!
        b00001010 "
        #20
        0!
        b00010100 "
        """;

    const string TwoStateVcd = """
        $timescale 1ns $end
        $scope module top $end
        $var wire 1 ! clk $end
        $var reg 8 " data $end
        $upscope $end
        $enddefinitions $end
        #0
        0!
        b00000000 "
        #10
        1!
        b00001010 "
        #20
        0!
        b00010100 "
        """;

    const string HardMismatchVcd = """
        $timescale 1ns $end
        $scope module top $end
        $var wire 1 ! clk $end
        $var reg 8 " data $end
        $upscope $end
        $enddefinitions $end
        #0
        0!
        bxxxxxxxx "
        #10
        1!
        b00001010 "
        #20
        0!
        b00010101 "
        """;

    [Fact]
    public void VcdParserDetectsXOptimismAndHardValueMismatches()
    {
        var left = VcdParser.Parse(FourStateVcd);
        var rightTwoState = VcdParser.Parse(TwoStateVcd);
        var rightHard = VcdParser.Parse(HardMismatchVcd);

        var xOpt = VcdParser.Compare("icarus.vcd", left, "verilator.vcd", rightTwoState);
        Assert.True(xOpt.Divergent);
        Assert.Equal(1, xOpt.XOptimismCount);
        Assert.Equal(0, xOpt.ValueMismatchCount);
        Assert.Equal(0UL, xOpt.FirstDivergence!.Time);
        Assert.Equal("top.data", xOpt.FirstDivergence.Signal);
        Assert.True(xOpt.FirstDivergence.IsXOptimism);

        var hard = VcdParser.Compare("icarus.vcd", left, "broken.vcd", rightHard);
        Assert.True(hard.Divergent);
        Assert.Equal(0, hard.XOptimismCount);
        Assert.Equal(1, hard.ValueMismatchCount);
        Assert.Equal(20UL, hard.FirstDivergence!.Time);
        Assert.False(hard.FirstDivergence.IsXOptimism);
        Assert.Equal([0], hard.FirstDivergence.DifferingBits);
    }

    [Fact]
    public void DiffSimAndInspectCommandsProduceStructuredJsonAndInteractiveHtml()
    {
        var temp = Path.Combine(Path.GetTempPath(), "stb-diff-inspect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            string leftPath = Path.Combine(temp, "icarus.vcd");
            string rightPath = Path.Combine(temp, "verilator.vcd");
            string diffJson = Path.Combine(temp, "diff.json");
            string resultsPath = Path.Combine(temp, "results.json");
            string eventsPath = Path.Combine(temp, "events.jsonl");
            string covPath = Path.Combine(temp, "coverage.json");
            string htmlPath = Path.Combine(temp, "timeline.html");

            File.WriteAllText(leftPath, FourStateVcd);
            File.WriteAllText(rightPath, TwoStateVcd);
            File.WriteAllText(resultsPath, """[{"Name":"CheckTransfer","Status":"passed","Seed":1,"Seconds":0.012}]""");
            File.WriteAllText(eventsPath, """{"TimeStep":10,"Level":"Info","TaskName":"driver","SourceFile":"Tests.cs","SourceLine":42,"Message":"Sent 0x0A"}""" + "\n");
            File.WriteAllText(covPath, """{"SchemaVersion":1,"Kind":"functional","Tests":[{"Test":"CheckTransfer","Coverage":{"Percent":100.0,"Points":[{"Name":"payload","Samples":2,"Percent":100.0}]}}]}""");

            var context = new ToolContext(temp);

            // Default diff-sim fails on X-optimism.
            Assert.Throws<InvalidDataException>(() => DiffSimCommand.Execute(context, ["--left", leftPath, "--right", rightPath, "--output", diffJson]));
            using (var doc = JsonDocument.Parse(File.ReadAllText(diffJson)))
            {
                Assert.Equal(1, doc.RootElement.GetProperty("XOptimismCount").GetInt32());
                Assert.Equal(0, doc.RootElement.GetProperty("ValueMismatchCount").GetInt32());
            }

            // --allow-x-optimism succeeds when only X-optimism differs.
            DiffSimCommand.Execute(context, ["--left", leftPath, "--right", rightPath, "--allow-x-optimism"]);

            // inspect generates self-contained interactive HTML fusing all four artifacts + diff.
            InspectCommand.Execute(context, [
                "--output", htmlPath,
                "--results", resultsPath,
                "--events", eventsPath,
                "--coverage", covPath,
                "--vcd", leftPath,
                "--compare-vcd", rightPath,
                "--title", "Unit Test Explorer"
            ]);
            string html = File.ReadAllText(htmlPath);
            Assert.Contains("<!DOCTYPE html>", html, StringComparison.Ordinal);
            Assert.Contains("Unit Test Explorer", html, StringComparison.Ordinal);
            Assert.Contains("top.data", html, StringComparison.Ordinal);
            Assert.Contains("Sent 0x0A", html, StringComparison.Ordinal);
            Assert.Contains("XOptimismCount", html, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
