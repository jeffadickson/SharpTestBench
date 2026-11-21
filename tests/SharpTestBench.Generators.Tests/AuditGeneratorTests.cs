using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using SharpTestBench.Generators;
using Xunit;

public sealed class AuditGeneratorTests
{
    sealed class FileText(string path, string text) : AdditionalText
    {
        public override string Path => path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }

    static CancellationToken Cancellation => Xunit.TestContext.Current.CancellationToken;

    static CSharpCompilation Compilation() => CSharpCompilation.Create("Consumer",
        [],
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Append(typeof(SharpTestBench.IWidth).Assembly.Location)
            .Distinct().Select(path => MetadataReference.CreateFromFile(path)),
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    static GeneratorDriver Driver(string xml) => CSharpGeneratorDriver.Create([new BindingGenerator().AsSourceGenerator()],
        [new FileText("ports.stb.xml", xml)]);

    [Theory]
    [InlineData("file")]
    [InlineData("union")]
    [InlineData("closed")]
    [InlineData("extension")]
    [InlineData("record")]
    [InlineData("var")]
    public void RejectContextualTypeKeywords(string keyword)
    {
        string xml = $"<Bindings namespace='Demo' class='{keyword}'><Signal name='Data' width='8'><Child name='data'/></Signal></Bindings>";
        var diagnostics = Driver(xml).RunGenerators(Compilation(), Cancellation).GetRunResult().Diagnostics;
        Assert.Contains(diagnostics, d => d.Id == "STBGEN001");
    }

    [Fact]
    public void GeneratedOutputDisablesCs1591AndChecksRootForNull()
    {
        const string xml = "<Bindings namespace='Demo' class='Ports'><Signal name='Data' width='8'><Child name='data'/></Signal></Bindings>";
        var source = Driver(xml).RunGenerators(Compilation(), Cancellation).GetRunResult().GeneratedTrees.Single().ToString();
        Assert.Contains("#pragma warning disable CS1591", source, StringComparison.Ordinal);
        Assert.Contains("global::System.ArgumentNullException.ThrowIfNull(root);", source, StringComparison.Ordinal);
    }
}
