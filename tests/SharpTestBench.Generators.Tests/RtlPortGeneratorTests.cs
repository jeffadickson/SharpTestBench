using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using SharpTestBench;
using SharpTestBench.Generators;
using Xunit;

public sealed class RtlPortGeneratorTests
{
    sealed class FileText(string path, string text) : AdditionalText
    {
        public override string Path => path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }

    static CancellationToken Cancellation => Xunit.TestContext.Current.CancellationToken;

    static (GeneratorDriverRunResult Run, Assembly? Compiled, IReadOnlyList<Diagnostic> Diagnostics) CompileRtl(string fileName, string rtl)
    {
        var baseComp = CSharpCompilation.Create("GeneratedRtlConsumer",
            [],
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                .Append(typeof(IWidth).Assembly.Location)
                .Distinct()
                .Select(path => MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new RtlPortGenerator().AsSourceGenerator()],
            [new FileText(fileName, rtl)]);
        driver = driver.RunGeneratorsAndUpdateCompilation(baseComp, out var updated, out var genDiags, Cancellation);
        var run = driver.GetRunResult();
        if (genDiags.Any(d => d.Severity == DiagnosticSeverity.Error))
            return (run, null, genDiags);

        using var pe = new MemoryStream();
        var emit = updated.Emit(pe, cancellationToken: Cancellation);
        if (!emit.Success)
            return (run, null, emit.Diagnostics);
        return (run, Assembly.Load(pe.ToArray()), emit.Diagnostics);
    }

    [Fact]
    public void SystemVerilogModuleGeneratesTypedDutAndDirectBinder()
    {
        const string sv = """
            // stb:namespace=Demo.Rtl
            module axi_fifo #(
                parameter DATA_W = 16,
                parameter ADDR_W = 8
            ) (
                input  logic clk,
                input  logic rst_n,
                input  logic signed [DATA_W-1:0] din,
                output logic [DATA_W-1:0] dout,
                output logic [ADDR_W-1:0] level
            );
            endmodule
            """;

        var (run, assembly, diags) = CompileRtl("axi_fifo.sv", sv);
        Assert.Empty(run.Diagnostics);
        Assert.NotNull(assembly);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);

        var dutType = assembly!.GetType("Demo.Rtl.AxiFifoDut")!;
        Assert.Equal("axi_fifo", (string)dutType.GetField("ModuleName")!.GetRawConstantValue()!);
        Assert.Equal(16L, (long)dutType.GetField("ParamDataW")!.GetRawConstantValue()!);
        Assert.Equal(8L, (long)dutType.GetField("ParamAddrW")!.GetRawConstantValue()!);

        var dinProp = dutType.GetProperty("Din")!;
        Assert.Contains("SignedSignal", dinProp.PropertyType.FullName, StringComparison.Ordinal);

        var schema = (System.Collections.IEnumerable)dutType.GetProperty("Schema")!.GetValue(null)!;
        var names = schema.Cast<object>().Select(o => (string)o.GetType().GetProperty("Name")!.GetValue(o)!).ToList();
        Assert.Equal(["clk", "rst_n", "din", "dout", "level"], names);
    }

    [Fact]
    public void VhdlEntityGeneratesTypedPortsWithGenericWidths()
    {
        const string vhd = """
            -- stb:namespace=Demo.Vhdl
            entity fir_filter is
                generic (
                    DATA_W : integer := 12
                );
                port (
                    clk   : in  std_logic;
                    din   : in  signed(DATA_W-1 downto 0);
                    dout  : out std_logic_vector(15 downto 0)
                );
            end entity fir_filter;
            """;

        var (run, assembly, diags) = CompileRtl("fir_filter.vhd", vhd);
        Assert.Empty(run.Diagnostics);
        Assert.NotNull(assembly);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);

        var dutType = assembly!.GetType("Demo.Vhdl.FirFilterDut")!;
        Assert.Equal(12L, (long)dutType.GetField("ParamDataW")!.GetRawConstantValue()!);
        Assert.NotNull(dutType.GetNestedType("Width12"));
        Assert.NotNull(dutType.GetNestedType("Width16"));
        Assert.Contains("SignedSignal", dutType.GetProperty("Din")!.PropertyType.FullName, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateRtlPortReportsStbgen003()
    {
        const string badSv = """
            module dup_ports (
                input logic clk,
                output logic clk
            );
            endmodule
            """;

        var (run, assembly, _) = CompileRtl("dup.sv", badSv);
        Assert.Null(assembly);
        Assert.Contains(run.Diagnostics, d => d.Id == "STBGEN003" && d.GetMessage().Contains("Duplicate port", StringComparison.Ordinal));
    }
}
