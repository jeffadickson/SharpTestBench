using SharpTestBench.Tools;
using Xunit;

[CollectionDefinition("Parity process environment", DisableParallelization = true)]
public sealed class ParityEnvironmentCollection;

[Collection("Parity process environment")]
public sealed class ParityEnvironmentTests
{
    [Fact]
    public void ChildOverridesRemoveInheritedControlsAndAllowExplicitFixtureValues()
    {
        var previous = ParityContracts.SelectionVariables.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var name in ParityContracts.SelectionVariables) Environment.SetEnvironmentVariable(name, "poison");
            var environment = ParityContracts.ChildEnvironment(ParityContracts.EnvironmentValues());
            foreach (var name in ParityContracts.SelectionVariables) Assert.Null(environment[name]);
            environment["DSP_FAULT"] = "1";
            string[] probe = OperatingSystem.IsWindows() ? ["cmd", "/c", "set"] : ["/usr/bin/env"];
            var result = new CommandRunner().Run(probe, Environment.CurrentDirectory, environment, capture: true, timeout: TimeSpan.FromSeconds(20));
            var actual = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var raw in result.Output.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                var eq = line.IndexOf('=');
                if (eq > 0) actual[line[..eq]] = line[(eq + 1)..];
            }
            foreach (var name in ParityContracts.SelectionVariables.Where(name => name != "DSP_FAULT"))
                Assert.False(actual.ContainsKey(name), name);
            Assert.Equal("1", actual["DSP_FAULT"]);
            Assert.Equal(Environment.GetEnvironmentVariable("PATH"), actual["PATH"]);
        }
        finally
        {
            foreach (var (name, value) in previous) Environment.SetEnvironmentVariable(name, value);
        }
    }

    [Fact]
    public void CleanEnvironmentRetainsItsCompleteEnvironmentContract()
    {
        var original = new Dictionary<string, string?> { ["CS_TEST_FILTER"] = "poison", ["PATH"] = "tool-path" };
        var clean = ParityContracts.CleanEnvironment(original);
        Assert.False(clean.ContainsKey("CS_TEST_FILTER"));
        Assert.Equal("tool-path", clean["PATH"]);
        Assert.Equal("poison", original["CS_TEST_FILTER"]);
    }

    [Fact]
    public void SimulatorEnvironmentPreservesInheritedSearchPathWithPlatformCasing()
    {
        var loader = NativeBuildCommand.LoaderPath;
        var inheritedKey = OperatingSystem.IsWindows() ? "Path" : loader;
        var original = new Dictionary<string, string?> { [inheritedKey] = "existing-tools", ["UNRELATED"] = "keep" };
        var environment = LegacyRunCommand.SimulatorEnvironment(original, "host-dir", "adapter-dir");
        Assert.Equal(string.Join(Path.PathSeparator, "host-dir", "adapter-dir", "existing-tools"), environment[loader]);
        Assert.Equal("keep", environment["UNRELATED"]);
        Assert.Equal("existing-tools", original[inheritedKey]);
        Assert.Single(environment.Keys, key => string.Equals(key, loader, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
    }
}
