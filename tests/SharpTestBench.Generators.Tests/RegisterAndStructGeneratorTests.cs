using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using SharpTestBench.Generators;
using Xunit;

public sealed class RegisterAndStructGeneratorTests
{
    sealed class FileText(string path, string text) : AdditionalText
    {
        public override string Path => path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }

    static CancellationToken Cancellation => Xunit.TestContext.Current.CancellationToken;

    static CSharpCompilation CreateCompilation() => CSharpCompilation.Create("GeneratedSpecConsumer",
        [],
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(SharpTestBench.IWidth).Assembly.Location)
            .Distinct()
            .Select(path => MetadataReference.CreateFromFile(path)),
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    static (GeneratorDriverRunResult Run, Assembly? Compiled, IReadOnlyList<Diagnostic> CompileDiagnostics) CompileSpec(string fileName, string content)
    {
        var baseComp = CreateCompilation();
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new RegisterAndStructGenerator().AsSourceGenerator()],
            [new FileText(fileName, content)]);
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
    public void SystemRdlGeneratesTypedRegistersAndWorkingCsrMirror()
    {
        const string rdl = """
            // Example UART register block
            addrmap uart_csr {
                namespace = "Demo.Uart";
                reg {
                    field { sw = rw; reset = 1; } enable[0:0];
                    field { sw = rw; reset = 0x5; } baud_div[7:4];
                    field { sw = r; reset = 0xA; } rev[15:12];
                } ctrl @ 0x0;
                reg {
                    field { sw = woclr; reset = 0x3; } irq_flags[1:0];
                    field { sw = rclr; reset = 1; } rx_overrun[2:2];
                } status @ 0x4;
            };
            """;

        var (run, assembly, diags) = CompileSpec("uart.rdl", rdl);
        Assert.Empty(run.Diagnostics);
        Assert.NotNull(assembly);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);

        // Exercise generated CtrlValue typed struct and UartCsrMirror predictor via reflection.
        var ctrlType = assembly!.GetType("Demo.Uart.CtrlValue")!;
        object resetCtrl = ctrlType.GetProperty("Reset")!.GetValue(null)!;
        Assert.Equal(0xA051UL, (ulong)ctrlType.GetProperty("Raw")!.GetValue(resetCtrl)!);
        Assert.Equal(1UL, (ulong)ctrlType.GetProperty("Enable")!.GetValue(resetCtrl)!);
        Assert.Equal(5UL, (ulong)ctrlType.GetProperty("BaudDiv")!.GetValue(resetCtrl)!);
        Assert.Equal(0xAUL, (ulong)ctrlType.GetProperty("Rev")!.GetValue(resetCtrl)!);

        object updated = ctrlType.GetMethod("WithBaudDiv")!.Invoke(resetCtrl, [0xCUL])!;
        Assert.Equal(0xA0C1UL, (ulong)ctrlType.GetProperty("Raw")!.GetValue(updated)!);

        var mirrorType = assembly.GetType("Demo.Uart.UartCsrMirror")!;
        object mirror = Activator.CreateInstance(mirrorType)!;
        var predictWrite = mirrorType.GetMethod("PredictWrite")!;
        var checkRead = mirrorType.GetMethod("CheckRead")!;

        // Writing to RO field rev must not alter rev, while RW fields update.
        ulong afterCtrlWrite = (ulong)predictWrite.Invoke(mirror, [0x0UL, 0xF0C0UL])!;
        Assert.Equal(0xA0C0UL, afterCtrlWrite);
        checkRead.Invoke(mirror, [0x0UL, 0xA0C0UL]);

        // W1C clears bit 0 only when 1 is written; RCLR clears rx_overrun after CheckRead.
        ulong afterW1C = (ulong)predictWrite.Invoke(mirror, [0x4UL, 0x1UL])!;
        Assert.Equal(0x6UL, afterW1C); // bit 0 cleared (0x3->0x2), bit 2 rx_overrun still 1 => 0b110 = 6
        checkRead.Invoke(mirror, [0x4UL, 0x6UL]);
        // Subsequent read expects rx_overrun cleared to 0 => 0b010 = 2.
        checkRead.Invoke(mirror, [0x4UL, 0x2UL]);
    }

    [Fact]
    public void IpXactGeneratesTypedRegistersAndMirror()
    {
        const string ipxact = """
            <component namespace="Demo.Spi">
              <memoryMaps>
                <memoryMap>
                  <addressBlock>
                    <name>spi_regs</name>
                    <register>
                      <name>config</name>
                      <addressOffset>0x10</addressOffset>
                      <size>32</size>
                      <reset><value>0x00000011</value></reset>
                      <field>
                        <name>cpol</name>
                        <bitOffset>0</bitOffset>
                        <bitWidth>1</bitWidth>
                        <access>read-write</access>
                      </field>
                      <field>
                        <name>prescale</name>
                        <bitOffset>4</bitOffset>
                        <bitWidth>4</bitWidth>
                        <access>read-write</access>
                      </field>
                    </register>
                  </addressBlock>
                </memoryMap>
              </memoryMaps>
            </component>
            """;

        var (run, assembly, diags) = CompileSpec("spi.ipxact.xml", ipxact);
        Assert.Empty(run.Diagnostics);
        Assert.NotNull(assembly);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);

        var mirrorType = assembly!.GetType("Demo.Spi.SpiRegsMirror")!;
        object mirror = Activator.CreateInstance(mirrorType)!;
        ulong expected = (ulong)mirrorType.GetMethod("Expected")!.Invoke(mirror, [0x10UL])!;
        Assert.Equal(0x11UL, expected);
    }

    [Fact]
    public void PackedStructManifestGeneratesTypedWidthAndFieldView()
    {
        const string xml = """
            <PackedStruct namespace="Demo.Frames" name="PacketHeader">
              <Field name="Version" bits="4" />
              <Field name="Opcode" bits="4" />
              <Field name="Payload" bits="8" />
            </PackedStruct>
            """;

        var (run, assembly, diags) = CompileSpec("header.stbstruct.xml", xml);
        Assert.Empty(run.Diagnostics);
        Assert.NotNull(assembly);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);

        var viewType = assembly!.GetType("Demo.Frames.PacketHeaderView")!;
        var layout = (SharpTestBench.PackedStructLayout)viewType.GetProperty("Layout")!.GetValue(null)!;
        Assert.Equal(16, layout.TotalBits);
        Assert.Equal(12, layout["Version"].BitOffset);
        Assert.Equal(8, layout["Opcode"].BitOffset);
        Assert.Equal(0, layout["Payload"].BitOffset);
    }

    [Fact]
    public void RejectsOverlappingBitsWithStbgen002()
    {
        const string badRdl = """
            addrmap broken {
                reg {
                    field { sw = rw; } a[3:0];
                    field { sw = rw; } b[5:2];
                } bad_reg @ 0x0;
            };
            """;

        var (run, assembly, _) = CompileSpec("broken.rdl", badRdl);
        Assert.Null(assembly);
        Assert.Contains(run.Diagnostics, d => d.Id == "STBGEN002" && d.GetMessage().Contains("Overlapping", StringComparison.Ordinal));
    }
}
