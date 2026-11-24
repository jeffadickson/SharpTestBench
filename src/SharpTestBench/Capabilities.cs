namespace SharpTestBench;

/// <summary>Policy classification for a simulator capability.</summary>
public enum CapabilityStatus
{
    /// <summary>Capability is supported and verified for the simulator family and ABI.</summary>
    Supported,
    /// <summary>Capability depends on runtime probes, simulator version, or per-object availability.</summary>
    Conditional,
    /// <summary>Capability is unsupported or rejected by the simulator family or ABI.</summary>
    Unsupported,
    /// <summary>No validated contract exists for this simulator product or feature.</summary>
    Unverified
}

/// <summary>Recognized HDL simulator product family.</summary>
public enum SimulatorFamily
{
    /// <summary>Unrecognized simulator product.</summary>
    Unknown,
    /// <summary>Icarus Verilog simulator.</summary>
    Icarus,
    /// <summary>Verilator simulator.</summary>
    Verilator,
    /// <summary>GHDL VHDL simulator.</summary>
    Ghdl,
    /// <summary>NVC VHDL simulator.</summary>
    Nvc
}

/// <summary>Simulator or native ABI capability tracked by policy.</summary>
public enum SimulatorFeature
{
    /// <summary>Writing four-state (0, 1, X, Z) logic values.</summary>
    FourStateWrites,
    /// <summary>Writing nine-state VHDL logic values.</summary>
    NineStateWrites,
    /// <summary>Forcing and releasing HDL signal values.</summary>
    ForceRelease,
    /// <summary>Managed/native packed-plane vector transport (ABI bit 0).</summary>
    PackedPlaneTransport,
    /// <summary>Native packed-dimension range inference (ABI bit 1).</summary>
    NativePackedRanges,
    /// <summary>Discovery of top-level simulation root handles.</summary>
    RootDiscovery,
    /// <summary>Discovery of HDL package handles.</summary>
    PackageDiscovery,
    /// <summary>Discovery of signal driver handles.</summary>
    DriverDiscovery,
    /// <summary>Discovery of signal load handles.</summary>
    LoadDiscovery,
    /// <summary>Access to variables declared inside HDL packages.</summary>
    PackageVariables,
    /// <summary>Automatic schema inference for named packed structs.</summary>
    NamedStructInference,
    /// <summary>Preserving embedded NUL characters in fixed-length HDL strings.</summary>
    FixedStringNul,
    /// <summary>Preserving embedded NUL characters in dynamic HDL strings.</summary>
    DynamicStringNul,
    /// <summary>Per-handle HDL signedness metadata reporting.</summary>
    SignednessMetadata,
    /// <summary>Access to VHDL-specific HDL object kinds.</summary>
    VhdlObjects,
    /// <summary>Traversing hierarchy across mixed Verilog and VHDL boundaries.</summary>
    MixedLanguageTraversal,
    /// <summary>Immediate read visibility after writes without a delta cycle.</summary>
    ImmediateSignalVisibility,
    /// <summary>Value Change Dump (VCD) waveform capture.</summary>
    VcdCapture,
    /// <summary>Native timer-driven clock generation (ABI bit 4).</summary>
    NativeClock,
    /// <summary>Deterministic simulator wakeup from external threads.</summary>
    ExternalThreadWakeup,
    /// <summary>Native-paced valid/ready stream driving and capture (ABI bit 7).</summary>
    NativeStreamBridge,
    /// <summary>In-memory simulator state checkpointing and forking via registered provider (ABI bit 8).</summary>
    StateCheckpoint
}

/// <summary>Capability policy entry describing support status and supporting evidence for a feature.</summary>
/// <param name="Feature">Evaluated simulator feature.</param>
/// <param name="Status">Policy support classification for the feature.</param>
/// <param name="Explanation">Human-readable rationale for the classification.</param>
/// <param name="Evidence">Reference to documentation, tests, or issues backing the classification.</param>
public sealed record SimulatorCapability(SimulatorFeature Feature, CapabilityStatus Status,
    string Explanation, string Evidence)
{
    /// <summary>True when <see cref="Status"/> is <see cref="CapabilityStatus.Supported"/>.</summary>
    public bool IsSupported => Status == CapabilityStatus.Supported;
}

/// <summary>Conservative policy for the pinned adapters and tested product families.
/// This is not a live probe or a certification of every version of a simulator.</summary>
public sealed class SimulatorCapabilities
{
    readonly IReadOnlyDictionary<SimulatorFeature, SimulatorCapability> entries;
    /// <summary>Raw simulator product string reported by the backend.</summary>
    public string Product { get; }
    /// <summary>Recognized simulator family derived from <see cref="Product"/>.</summary>
    public SimulatorFamily Family { get; }
    /// <summary>Bitmask of native ABI feature flags advertised by the bridge.</summary>
    public ulong NativeFeatures { get; }
    /// <summary>Read-only collection of capability entries for all defined features.</summary>
    public IReadOnlyCollection<SimulatorCapability> All { get; }
    /// <summary>Gets the capability entry for the specified feature.</summary>
    public SimulatorCapability this[SimulatorFeature feature] => entries[feature];

    /// <summary>Throws <see cref="NotSupportedException"/> if the specified feature is not supported.</summary>
    public void Require(SimulatorFeature feature)
    {
        var capability = this[feature];
        if (!capability.IsSupported)
            throw new NotSupportedException($"{feature} is {capability.Status} for '{Product}': {capability.Explanation}");
    }

    /// <summary>Builds the conservative capability policy for a simulator product and native feature mask.</summary>
    public static SimulatorCapabilities Describe(string product, ulong nativeFeatures) => new(product, nativeFeatures);

    SimulatorCapabilities(string product, ulong nativeFeatures)
    {
        ArgumentNullException.ThrowIfNull(product);
        Product = product;
        NativeFeatures = nativeFeatures;
        string name = product.Trim();
        bool Named(string prefix) => name.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
            (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.Length > prefix.Length &&
             (char.IsWhiteSpace(name[prefix.Length]) || name[prefix.Length] == '('));
        Family = Named("Icarus Verilog") ? SimulatorFamily.Icarus : Named("Verilator") ? SimulatorFamily.Verilator :
            Named("GHDL") ? SimulatorFamily.Ghdl : Named("NVC") ? SimulatorFamily.Nvc : SimulatorFamily.Unknown;
        bool known = Family != SimulatorFamily.Unknown;
        bool vhdl = Family is SimulatorFamily.Ghdl or SimulatorFamily.Nvc;
        var map = Enum.GetValues<SimulatorFeature>().ToDictionary(f => f,
            f => new SimulatorCapability(f, CapabilityStatus.Unverified,
                "No validated contract for this product/operation; absence of evidence is not support.", "docs/CAPABILITIES.md"));
        void Set(SimulatorFeature f, CapabilityStatus status, string explanation, string evidence) =>
            map[f] = new(f, status, explanation, evidence);
        void Unsupported(SimulatorFeature f, string reason, string issue) =>
            Set(f, CapabilityStatus.Unsupported, reason, issue);
        if (known)
        {
            Set(SimulatorFeature.FourStateWrites, Family == SimulatorFamily.Verilator ? CapabilityStatus.Unsupported : CapabilityStatus.Supported,
                Family == SimulatorFamily.Verilator ? "Tested Verilator operation is two-state." : "X/Z transport verified on logic/vector fixtures.", "docs/VALIDATION.md");
            Set(SimulatorFeature.NineStateWrites, vhdl ? CapabilityStatus.Supported : CapabilityStatus.Unsupported,
                vhdl ? "Nine-state VHDL logic transport verified; object type must represent those states." : "Verilog logic does not preserve U/W/L/H/- as nine-state values.", "tests/VhdlIntegration/Tests.cs");
            Set(SimulatorFeature.VcdCapture, CapabilityStatus.Conditional, "Runner can capture VCD; type representation and available signals depend on the backend.", "docs/WAVEFORMS.md");
            Set(SimulatorFeature.ImmediateSignalVisibility, vhdl ? CapabilityStatus.Unsupported : CapabilityStatus.Supported,
                vhdl ? "VHDL signal writes require delta settling even with Immediate; variables have different semantics." : "Immediate visibility verified for Verilog register fixtures; races between writers remain possible.", "docs/TIMING_CONFORMANCE.md");
            Set(SimulatorFeature.SignednessMetadata, CapabilityStatus.Conditional, "Per-handle metadata can be absent; retain nullable signedness rather than infer it.", "docs/HDL_TYPES.md");
        }
        if (Family == SimulatorFamily.Icarus)
            Set(SimulatorFeature.ForceRelease, CapabilityStatus.Supported, "Force/deposit hold and release ordering verified on Icarus 11 and 12 fixtures.", "docs/TIMING_CONFORMANCE.md");
        else if (Family is SimulatorFamily.Verilator or SimulatorFamily.Nvc)
            Unsupported(SimulatorFeature.ForceRelease, "The tested force/deposit hold contract is not supported; operations are rejected.", "docs/OPEN_WORK.md");
        Set(SimulatorFeature.PackedPlaneTransport, (nativeFeatures & 1) != 0 ? CapabilityStatus.Supported : CapabilityStatus.Unsupported,
            "ABI feature bit 0 advertises managed/native packed planes; this does not establish simulator X/Z support or direct adapter transport.", "docs/NATIVE_ABI.md");
        Set(SimulatorFeature.NativePackedRanges,
            Family == SimulatorFamily.Verilator && (nativeFeatures & 2) != 0 ? CapabilityStatus.Conditional :
            (nativeFeatures & 2) == 0 ? CapabilityStatus.Unsupported : CapabilityStatus.Unverified,
            "Native packed-range inference requires ABI feature bit 1, the validated Verilator provider, and successful per-object dimensions/width checks.", "docs/DISCOVERY.md");
        if (Family == SimulatorFamily.Nvc)
            foreach (var feature in new[] { SimulatorFeature.RootDiscovery, SimulatorFeature.PackageDiscovery, SimulatorFeature.DriverDiscovery, SimulatorFeature.LoadDiscovery })
                Unsupported(feature, "The pinned VHPI adapter does not implement this iterator.", "docs/DISCOVERY.md");
        if (Family == SimulatorFamily.Verilator)
        {
            foreach (var feature in new[] { SimulatorFeature.DriverDiscovery, SimulatorFeature.LoadDiscovery })
                Unsupported(feature, "Tested Verilator VPI does not implement driver/load iteration.", "docs/DISCOVERY.md");
            Set(SimulatorFeature.PackageVariables, CapabilityStatus.Conditional, "Fixture package variable reads succeed; availability remains per-object.", "docs/DISCOVERY.md");
        }
        if (Family is SimulatorFamily.Icarus or SimulatorFamily.Verilator)
            foreach (var feature in new[] { SimulatorFeature.RootDiscovery, SimulatorFeature.PackageDiscovery })
                Set(feature, CapabilityStatus.Conditional, "Probe required. Package availability differs by version; empty iterators do not prove absence or completeness.", "docs/DISCOVERY.md");
        if (vhdl)
            Set(SimulatorFeature.VhdlObjects, CapabilityStatus.Conditional, "VHDL transport verified; GHDL VPI exposes fewer object kinds than NVC VHPI.", "docs/HDL_TYPES.md");
        if (Family == SimulatorFamily.Nvc)
            Set(SimulatorFeature.FixedStringNul, CapabilityStatus.Conditional, "NUL-preserving indexed-character transport is verified when fixed-string character handles are available.", "tests/VhdlIntegration/Tests.cs");
        Unsupported(SimulatorFeature.DynamicStringNul, "Current dynamic-string ABI is NUL terminated, not length aware.", "GitHub #14");
        Unsupported(SimulatorFeature.NamedStructInference, "Only explicit caller-provided packed-struct schemas are available.", "GitHub #10");
        Set(SimulatorFeature.NativeClock,
            (nativeFeatures & 16) == 0 ? CapabilityStatus.Unsupported :
            Family is SimulatorFamily.Icarus or SimulatorFamily.Verilator ? CapabilityStatus.Supported : CapabilityStatus.Unverified,
            "Native clock requires ABI bit 4; pulse/cancellation equivalence is validated on Icarus and Verilator. Other families use managed clocks.", "GitHub #19; tests/Integration/PerformanceTests.cs");
        Unsupported(SimulatorFeature.ExternalThreadWakeup, "External work has no deterministic native simulator wakeup bridge.", "GitHub #36");
        Set(SimulatorFeature.NativeStreamBridge,
            (nativeFeatures & 128) == 0 ? CapabilityStatus.Unsupported :
            Family is SimulatorFamily.Icarus or SimulatorFamily.Verilator ? CapabilityStatus.Conditional : CapabilityStatus.Unverified,
            "Native stream bridge requires ABI bit 7 and known valid/ready/data handles; managed fallback remains available.", "native/streams.inc");
        Set(SimulatorFeature.StateCheckpoint,
            (nativeFeatures & 256) == 0 ? CapabilityStatus.Unsupported :
            Family == SimulatorFamily.Verilator ? CapabilityStatus.Conditional : CapabilityStatus.Unsupported,
            "State checkpointing requires ABI bit 8 and an active simulator provider (e.g., Verilator --savable); probe cs_v1_checkpoint_supported() at runtime.", "native/checkpoints.inc");
        entries = new System.Collections.ObjectModel.ReadOnlyDictionary<SimulatorFeature, SimulatorCapability>(map);
        All = Array.AsReadOnly(Enum.GetValues<SimulatorFeature>().Select(f => map[f]).ToArray());
    }
}
