using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace SharpTestBench.Generators;

/// <summary>Incremental Roslyn generator producing compile-time typed CSR register maps,
/// CSR mirror/predictors, and packed-struct views from SystemRDL (<c>.rdl</c>),
/// IP-XACT (<c>.ipxact.xml</c>), and packed-struct (<c>.stbstruct.xml</c>) specifications.</summary>
[Generator(LanguageNames.CSharp)]
public sealed class RegisterAndStructGenerator : IIncrementalGenerator
{
    static readonly DiagnosticDescriptor InvalidSpec = new("STBGEN002", "Invalid HDL register or packed-struct specification",
        "{0}", "SharpTestBench", DiagnosticSeverity.Error, true);

    static readonly HashSet<string> DisallowedTypeKeywords = new(StringComparer.Ordinal)
    {
        "file", "var", "dynamic", "nint", "nuint", "record", "union", "closed", "extension"
    };

    /// <summary>Registers incremental parsing and code generation for <c>.rdl</c>, <c>.ipxact.xml</c>, and <c>.stbstruct.xml</c> files.</summary>
    /// <param name="context">Roslyn incremental pipeline context.</param>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var specs = context.AdditionalTextsProvider
            .Where(file =>
                file.Path.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase) ||
                file.Path.EndsWith(".ipxact.xml", StringComparison.OrdinalIgnoreCase) ||
                file.Path.EndsWith(".stbstruct.xml", StringComparison.OrdinalIgnoreCase))
            .Select((file, token) => (Path: file.Path, Text: file.GetText(token)?.ToString() ?? ""))
            .WithTrackingName("RegisterAndStructSpecs");

        context.RegisterSourceOutput(specs, (output, spec) => Generate(output, spec.Path, spec.Text));
    }

    sealed class FieldSpec
    {
        public string Name = "";
        public int Lsb;
        public int Width;
        public string Access = "ReadWrite";
        public ulong Reset;
    }

    sealed class RegisterSpec
    {
        public string Name = "";
        public ulong Offset;
        public int Width = 32;
        public List<FieldSpec> Fields = new();
    }

    sealed class AddrMapSpec
    {
        public string Namespace = "Generated.Registers";
        public string Name = "";
        public List<RegisterSpec> Registers = new();
    }

    static bool IsIdentifier(string name) =>
        !string.IsNullOrEmpty(name) &&
        SyntaxFacts.IsValidIdentifier(name) &&
        SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None &&
        !DisallowedTypeKeywords.Contains(name);

    static string ToPascal(string raw)
    {
        var parts = Regex.Split(raw, @"[^A-Za-z0-9]+").Where(p => p.Length > 0).ToArray();
        if (parts.Length == 0) throw new FormatException("Empty identifier: " + raw);
        var sb = new StringBuilder();
        foreach (var part in parts)
        {
            sb.Append(char.ToUpperInvariant(part[0]));
            if (part.Length > 1) sb.Append(part.Substring(1));
        }
        var result = sb.ToString();
        if (char.IsDigit(result[0])) result = "_" + result;
        if (!IsIdentifier(result)) throw new FormatException("Invalid generated identifier: " + result);
        return result;
    }

    static ulong ParseNumber(string text)
    {
        text = text.Trim().Replace("_", "");
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ulong.Parse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (text.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
            return Convert.ToUInt64(text.Substring(2), 2);
        var svTick = Regex.Match(text, @"^\d*'([hHbBdD])([0-9a-fA-F]+)$");
        if (svTick.Success)
        {
            char kind = char.ToLowerInvariant(svTick.Groups[1].Value[0]);
            string digits = svTick.Groups[2].Value;
            return kind == 'h' ? ulong.Parse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                : kind == 'b' ? Convert.ToUInt64(digits, 2)
                : ulong.Parse(digits, CultureInfo.InvariantCulture);
        }
        return ulong.Parse(text, CultureInfo.InvariantCulture);
    }

    static string MapAccess(string raw)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "rw": case "read-write": return "ReadWrite";
            case "r": case "ro": case "read-only": return "ReadOnly";
            case "w": case "wo": case "write-only": return "WriteOnly";
            case "woclr": case "w1c": case "write-one-to-clear": return "WriteOneToClear";
            case "rclr": case "read-clear": return "ReadClear";
            default: throw new FormatException("Unsupported CSR access policy: " + raw);
        }
    }

    static void Generate(SourceProductionContext context, string path, string text)
    {
        try
        {
            if (text.Length > 2 * 1024 * 1024) throw new FormatException("Specification exceeds 2 MiB limit.");
            if (path.EndsWith(".stbstruct.xml", StringComparison.OrdinalIgnoreCase))
            {
                GeneratePackedStruct(context, text);
            }
            else if (path.EndsWith(".ipxact.xml", StringComparison.OrdinalIgnoreCase))
            {
                var map = ParseIpXact(text);
                EmitAddrMap(context, map);
            }
            else if (path.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase))
            {
                var map = ParseSystemRdl(text);
                EmitAddrMap(context, map);
            }
        }
        catch (Exception error) when (error is FormatException || error is XmlException || error is ArgumentException || error is OverflowException)
        {
            context.ReportDiagnostic(Diagnostic.Create(InvalidSpec,
                Location.Create(path, new TextSpan(0, 0), new LinePositionSpan(new LinePosition(0, 0), new LinePosition(0, 0))), error.Message));
        }
    }

    static AddrMapSpec ParseSystemRdl(string text)
    {
        // Strip // and /* */ comments while preserving lines.
        string clean = Regex.Replace(text, @"/\*[\s\S]*?\*/|//[^\r\n]*", " ");
        var mapMatch = Regex.Match(clean, @"\baddrmap\s+([A-Za-z_][A-Za-z0-9_]*)\s*\{([\s\S]*)\}\s*;");
        if (!mapMatch.Success) throw new FormatException("SystemRDL requires an 'addrmap <name> { ... };' block.");

        var spec = new AddrMapSpec { Name = ToPascal(mapMatch.Groups[1].Value) };
        string body = mapMatch.Groups[2].Value;
        var nsMatch = Regex.Match(body, @"\bnamespace\s*=\s*""([^""]+)""\s*;");
        if (nsMatch.Success)
        {
            string ns = nsMatch.Groups[1].Value;
            if (!ns.Split('.').All(IsIdentifier)) throw new FormatException("Invalid SystemRDL namespace: " + ns);
            spec.Namespace = ns;
        }

        ulong nextOffset = 0;
        var regMatches = Regex.Matches(body, @"\breg\s*\{([\s\S]*?)\}\s*([A-Za-z_][A-Za-z0-9_]*)(?:\s*@\s*([0-9a-zA-Z_']+))?\s*;");
        if (regMatches.Count == 0) throw new FormatException("SystemRDL addrmap must declare at least one reg.");
        var regNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match rm in regMatches)
        {
            string regBody = rm.Groups[1].Value;
            string regName = ToPascal(rm.Groups[2].Value);
            if (!regNames.Add(regName)) throw new FormatException("Duplicate register: " + regName);
            ulong offset = rm.Groups[3].Success ? ParseNumber(rm.Groups[3].Value) : nextOffset;
            int regWidth = 32;
            var widthMatch = Regex.Match(regBody, @"\bregwidth\s*=\s*([0-9]+)\s*;");
            if (widthMatch.Success) regWidth = int.Parse(widthMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            if (regWidth != 32 && regWidth != 64 && regWidth != 16 && regWidth != 8)
                throw new FormatException("Register width must be 8, 16, 32, or 64 bits: " + regName);

            var reg = new RegisterSpec { Name = regName, Offset = offset, Width = regWidth };
            var fieldMatches = Regex.Matches(regBody, @"\bfield\s*\{([^}]*)\}\s*([A-Za-z_][A-Za-z0-9_]*)\s*\[\s*(\d+)(?:\s*:\s*(\d+))?\s*\](?:\s*=\s*([0-9a-zA-Z_']+))?\s*;");
            if (fieldMatches.Count == 0) throw new FormatException("Register has no fields: " + regName);
            foreach (Match fm in fieldMatches)
            {
                string props = fm.Groups[1].Value;
                string fieldName = ToPascal(fm.Groups[2].Value);
                int hi = int.Parse(fm.Groups[3].Value, CultureInfo.InvariantCulture);
                int lo = fm.Groups[4].Success ? int.Parse(fm.Groups[4].Value, CultureInfo.InvariantCulture) : hi;
                if (hi < lo || lo < 0 || hi >= regWidth)
                    throw new FormatException($"Field {regName}.{fieldName} bit range [{hi}:{lo}] exceeds {regWidth}-bit register.");
                string access = "ReadWrite";
                var swMatch = Regex.Match(props, @"\bsw\s*=\s*([a-zA-Z0-9_-]+)\s*;");
                if (swMatch.Success) access = MapAccess(swMatch.Groups[1].Value);
                ulong reset = 0;
                if (fm.Groups[5].Success) reset = ParseNumber(fm.Groups[5].Value);
                var resetProp = Regex.Match(props, @"\breset\s*=\s*([0-9a-zA-Z_']+)\s*;");
                if (resetProp.Success) reset = ParseNumber(resetProp.Groups[1].Value);
                int width = hi - lo + 1;
                ulong maxField = width == 64 ? ulong.MaxValue : ((1UL << width) - 1UL);
                if (reset > maxField)
                    throw new FormatException($"Reset value {reset} overflows {width}-bit field {regName}.{fieldName}.");
                reg.Fields.Add(new FieldSpec { Name = fieldName, Lsb = lo, Width = width, Access = access, Reset = reset });
            }
            ValidateRegisterFields(reg);
            spec.Registers.Add(reg);
            nextOffset = offset + (ulong)(regWidth / 8);
        }
        return spec;
    }

    static AddrMapSpec ParseIpXact(string text)
    {
        using var sr = new StringReader(text);
        using var xr = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var doc = XDocument.Load(xr);
        var root = doc.Root ?? throw new FormatException("Missing IP-XACT root element.");
        XElement? FindFirst(XContainer parent, string localName) =>
            parent.Descendants().FirstOrDefault(e => e.Name.LocalName == localName);

        var block = FindFirst(root, "addressBlock") ?? throw new FormatException("IP-XACT document missing <addressBlock>.");
        string mapName = ToPascal(FindFirst(block, "name")?.Value ?? "RegisterBlock");
        string ns = (string?)root.Attribute("namespace") ?? "Generated.IpXact";
        if (!ns.Split('.').All(IsIdentifier)) throw new FormatException("Invalid IP-XACT namespace: " + ns);

        var spec = new AddrMapSpec { Namespace = ns, Name = mapName };
        var regNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var regEl in block.Elements().Where(e => e.Name.LocalName == "register"))
        {
            string regName = ToPascal(regEl.Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value
                ?? throw new FormatException("IP-XACT <register> missing <name>."));
            if (!regNames.Add(regName)) throw new FormatException("Duplicate IP-XACT register: " + regName);
            ulong offset = ParseNumber(regEl.Elements().FirstOrDefault(e => e.Name.LocalName == "addressOffset")?.Value
                ?? throw new FormatException($"Register {regName} missing <addressOffset>."));
            int width = (int)ParseNumber(regEl.Elements().FirstOrDefault(e => e.Name.LocalName == "size")?.Value ?? "32");
            if (width != 8 && width != 16 && width != 32 && width != 64)
                throw new FormatException($"Register {regName} width {width} must be 8, 16, 32, or 64.");

            ulong regReset = 0;
            var regResetEl = regEl.Elements().FirstOrDefault(e => e.Name.LocalName == "reset");
            if (regResetEl is not null)
            {
                var val = regResetEl.Elements().FirstOrDefault(e => e.Name.LocalName == "value")?.Value;
                if (!string.IsNullOrWhiteSpace(val)) regReset = ParseNumber(val!);
            }

            var reg = new RegisterSpec { Name = regName, Offset = offset, Width = width };
            foreach (var fieldEl in regEl.Elements().Where(e => e.Name.LocalName == "field"))
            {
                string fName = ToPascal(fieldEl.Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value
                    ?? throw new FormatException($"Field in {regName} missing <name>."));
                int lsb = (int)ParseNumber(fieldEl.Elements().FirstOrDefault(e => e.Name.LocalName == "bitOffset")?.Value
                    ?? throw new FormatException($"Field {regName}.{fName} missing <bitOffset>."));
                int fWidth = (int)ParseNumber(fieldEl.Elements().FirstOrDefault(e => e.Name.LocalName == "bitWidth")?.Value
                    ?? throw new FormatException($"Field {regName}.{fName} missing <bitWidth>."));
                if (lsb < 0 || fWidth < 1 || lsb + fWidth > width)
                    throw new FormatException($"Field {regName}.{fName} exceeds {width}-bit register.");
                string accessText = fieldEl.Elements().FirstOrDefault(e => e.Name.LocalName == "access")?.Value ?? "read-write";
                string modWrite = fieldEl.Elements().FirstOrDefault(e => e.Name.LocalName == "modifiedWriteValue")?.Value ?? "";
                string readAct = fieldEl.Elements().FirstOrDefault(e => e.Name.LocalName == "readAction")?.Value ?? "";
                string access = modWrite.Equals("oneToClear", StringComparison.OrdinalIgnoreCase) ? "WriteOneToClear"
                    : readAct.Equals("clear", StringComparison.OrdinalIgnoreCase) ? "ReadClear"
                    : MapAccess(accessText);

                ulong fieldMask = fWidth == 64 ? ulong.MaxValue : ((1UL << fWidth) - 1UL);
                ulong fReset = (regReset >> lsb) & fieldMask;
                var fResetEl = fieldEl.Elements().FirstOrDefault(e => e.Name.LocalName == "reset");
                if (fResetEl is not null)
                {
                    var fVal = fResetEl.Elements().FirstOrDefault(e => e.Name.LocalName == "value")?.Value;
                    if (!string.IsNullOrWhiteSpace(fVal)) fReset = ParseNumber(fVal!);
                }
                if (fReset > fieldMask) throw new FormatException($"Reset value overflows {regName}.{fName}.");
                reg.Fields.Add(new FieldSpec { Name = fName, Lsb = lsb, Width = fWidth, Access = access, Reset = fReset });
            }
            if (reg.Fields.Count == 0) throw new FormatException($"IP-XACT register {regName} has no fields.");
            ValidateRegisterFields(reg);
            spec.Registers.Add(reg);
        }
        if (spec.Registers.Count == 0) throw new FormatException("IP-XACT addressBlock has no registers.");
        return spec;
    }

    static void ValidateRegisterFields(RegisterSpec reg)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        ulong occupied = 0;
        foreach (var field in reg.Fields)
        {
            if (!names.Add(field.Name)) throw new FormatException($"Duplicate field {reg.Name}.{field.Name}.");
            ulong mask = (field.Width == 64 ? ulong.MaxValue : ((1UL << field.Width) - 1UL)) << field.Lsb;
            if ((occupied & mask) != 0) throw new FormatException($"Overlapping bit range in {reg.Name}.{field.Name}.");
            occupied |= mask;
        }
        reg.Fields.Sort((a, b) => a.Lsb.CompareTo(b.Lsb));
    }

    static void EmitAddrMap(SourceProductionContext context, AddrMapSpec map)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#pragma warning disable CS1591");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine($"namespace {map.Namespace}");
        sb.AppendLine("{");
        sb.AppendLine($"public enum {map.Name}Access {{ ReadWrite, ReadOnly, WriteOnly, WriteOneToClear, ReadClear }}");
        sb.AppendLine($"public sealed record {map.Name}FieldMeta(string Name, int Lsb, int Width, {map.Name}Access Access, ulong ResetValue);");
        sb.AppendLine($"public sealed record {map.Name}RegisterMeta(string Name, ulong Offset, int Width, ulong ResetValue, IReadOnlyList<{map.Name}FieldMeta> Fields);");

        foreach (var reg in map.Registers)
        {
            ulong regReset = 0;
            foreach (var f in reg.Fields) regReset |= (f.Reset << f.Lsb);
            sb.AppendLine($"public readonly record struct {reg.Name}Value(ulong Raw)");
            sb.AppendLine("{");
            sb.AppendLine($"    public const ulong AddressOffset = 0x{reg.Offset:X}UL;");
            sb.AppendLine($"    public const int BitWidth = {reg.Width};");
            sb.AppendLine($"    public const ulong ResetRaw = 0x{regReset:X}UL;");
            sb.AppendLine($"    public static {reg.Name}Value Reset => new(ResetRaw);");
            foreach (var f in reg.Fields)
            {
                ulong mask = f.Width == 64 ? ulong.MaxValue : ((1UL << f.Width) - 1UL);
                sb.AppendLine($"    public const int {f.Name}Lsb = {f.Lsb};");
                sb.AppendLine($"    public const int {f.Name}Width = {f.Width};");
                sb.AppendLine($"    public const ulong {f.Name}Mask = 0x{mask:X}UL;");
                sb.AppendLine($"    public ulong {f.Name} => (Raw >> {f.Lsb}) & 0x{mask:X}UL;");
                sb.AppendLine($"    public {reg.Name}Value With{f.Name}(ulong value)");
                sb.AppendLine("    {");
                sb.AppendLine($"        if (value > 0x{mask:X}UL) throw new OverflowException(\"Field {reg.Name}.{f.Name} accepts 0..0x{mask:X}\");");
                sb.AppendLine($"        return new((Raw & ~(0x{mask:X}UL << {f.Lsb})) | ((value & 0x{mask:X}UL) << {f.Lsb}));");
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
        }

        sb.AppendLine($"public sealed class {map.Name}Mirror");
        sb.AppendLine("{");
        sb.AppendLine($"    readonly Dictionary<ulong, {map.Name}RegisterMeta> byOffset = new();");
        sb.AppendLine("    readonly Dictionary<ulong, ulong> shadow = new();");
        sb.AppendLine($"    public IReadOnlyList<{map.Name}RegisterMeta> Registers {{ get; }}");
        sb.AppendLine($"    public {map.Name}Mirror()");
        sb.AppendLine("    {");
        sb.AppendLine($"        var list = new List<{map.Name}RegisterMeta>");
        sb.AppendLine("        {");
        foreach (var reg in map.Registers)
        {
            ulong regReset = 0;
            foreach (var f in reg.Fields) regReset |= (f.Reset << f.Lsb);
            sb.Append($"            new(\"{reg.Name}\", 0x{reg.Offset:X}UL, {reg.Width}, 0x{regReset:X}UL, new {map.Name}FieldMeta[] {{ ");
            sb.Append(string.Join(", ", reg.Fields.Select(f =>
                $"new(\"{f.Name}\", {f.Lsb}, {f.Width}, {map.Name}Access.{f.Access}, 0x{f.Reset:X}UL)")));
            sb.AppendLine(" }),");
        }
        sb.AppendLine("        };");
        sb.AppendLine("        Registers = list.AsReadOnly();");
        sb.AppendLine("        foreach (var reg in list) byOffset.Add(reg.Offset, reg);");
        sb.AppendLine("        Reset();");
        sb.AppendLine("    }");
        sb.AppendLine("    public void Reset() { shadow.Clear(); foreach (var reg in Registers) shadow[reg.Offset] = reg.ResetValue; }");
        sb.AppendLine("    public ulong Expected(ulong offset) => shadow.TryGetValue(offset, out ulong value) ? value : throw new KeyNotFoundException($\"Unknown CSR offset 0x{offset:X}\");");
        sb.AppendLine("    public ulong PredictWrite(ulong offset, ulong written)");
        sb.AppendLine("    {");
        sb.AppendLine("        if (!byOffset.TryGetValue(offset, out var reg)) throw new KeyNotFoundException($\"Unknown CSR offset 0x{offset:X}\");");
        sb.AppendLine("        ulong next = shadow[offset];");
        sb.AppendLine("        foreach (var f in reg.Fields)");
        sb.AppendLine("        {");
        sb.AppendLine("            ulong mask = (f.Width == 64 ? ulong.MaxValue : ((1UL << f.Width) - 1UL)) << f.Lsb;");
        sb.AppendLine("            ulong fieldBits = written & mask;");
        sb.AppendLine($"            if (f.Access is {map.Name}Access.ReadWrite or {map.Name}Access.WriteOnly)");
        sb.AppendLine("                next = (next & ~mask) | fieldBits;");
        sb.AppendLine($"            else if (f.Access == {map.Name}Access.WriteOneToClear)");
        sb.AppendLine("                next &= ~fieldBits;");
        sb.AppendLine("        }");
        sb.AppendLine("        shadow[offset] = next;");
        sb.AppendLine("        return next;");
        sb.AppendLine("    }");
        sb.AppendLine("    public void CheckRead(ulong offset, ulong observed)");
        sb.AppendLine("    {");
        sb.AppendLine("        if (!byOffset.TryGetValue(offset, out var reg)) throw new KeyNotFoundException($\"Unknown CSR offset 0x{offset:X}\");");
        sb.AppendLine("        ulong expected = shadow[offset];");
        sb.AppendLine("        ulong checkMask = 0;");
        sb.AppendLine("        ulong clearMask = 0;");
        sb.AppendLine("        foreach (var f in reg.Fields)");
        sb.AppendLine("        {");
        sb.AppendLine("            ulong mask = (f.Width == 64 ? ulong.MaxValue : ((1UL << f.Width) - 1UL)) << f.Lsb;");
        sb.AppendLine($"            if (f.Access != {map.Name}Access.WriteOnly) checkMask |= mask;");
        sb.AppendLine($"            if (f.Access == {map.Name}Access.ReadClear) clearMask |= mask;");
        sb.AppendLine("        }");
        sb.AppendLine("        if ((observed & checkMask) != (expected & checkMask))");
        sb.AppendLine("            throw new InvalidOperationException($\"CSR {reg.Name} @ 0x{offset:X} mismatch: expected 0x{expected & checkMask:X}, observed 0x{observed & checkMask:X}\");");
        sb.AppendLine("        if (clearMask != 0) shadow[offset] = expected & ~clearMask;");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine("}");
        context.AddSource($"{map.Namespace}.{map.Name}.g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
    }

    static void GeneratePackedStruct(SourceProductionContext context, string text)
    {
        using var sr = new StringReader(text);
        using var xr = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var root = XDocument.Load(xr).Root ?? throw new FormatException("Missing PackedStruct root element.");
        if (root.Name != "PackedStruct") throw new FormatException("Root must be <PackedStruct>.");
        string ns = (string?)root.Attribute("namespace") ?? throw new FormatException("PackedStruct missing namespace.");
        string name = (string?)root.Attribute("name") ?? throw new FormatException("PackedStruct missing name.");
        if (!ns.Split('.').All(IsIdentifier) || !IsIdentifier(name) || name.StartsWith("Width", StringComparison.Ordinal))
            throw new FormatException("Invalid PackedStruct namespace or name.");

        var fields = new List<(string Name, int Bits)>();
        var used = new HashSet<string>(StringComparer.Ordinal) { name };
        int totalBits = 0;
        foreach (var el in root.Elements())
        {
            if (el.Name != "Field") throw new FormatException("Only <Field> children are supported in <PackedStruct>.");
            string fName = (string?)el.Attribute("name") ?? throw new FormatException("Field missing name.");
            if (!IsIdentifier(fName) || !used.Add(fName) || fName.StartsWith("Width", StringComparison.Ordinal))
                throw new FormatException("Invalid or duplicate field name: " + fName);
            if (!int.TryParse((string?)el.Attribute("bits"), NumberStyles.None, CultureInfo.InvariantCulture, out int bits) || bits < 1 || bits > 1048576)
                throw new FormatException($"Invalid field width on {fName}.");
            totalBits = checked(totalBits + bits);
            fields.Add((fName, bits));
        }
        if (fields.Count == 0) throw new FormatException("PackedStruct requires at least one <Field>.");

        var distinctWidths = fields.Select(f => f.Bits).Append(totalBits).Distinct().OrderBy(w => w).ToArray();
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#pragma warning disable CS1591");
        sb.AppendLine("#nullable enable");
        sb.AppendLine($"namespace {ns}");
        sb.AppendLine("{");
        sb.AppendLine($"public sealed class {name}View");
        sb.AppendLine("{");
        foreach (int w in distinctWidths)
            sb.AppendLine($"    public readonly struct Width{w} : global::SharpTestBench.IWidth {{ public static int Bits => {w}; }}");
        sb.Append("    public static global::SharpTestBench.PackedStructLayout Layout { get; } = new(");
        sb.Append(string.Join(", ", fields.Select(f => $"new global::SharpTestBench.PackedMember(\"{f.Name}\", {f.Bits})")));
        sb.AppendLine(");");
        sb.AppendLine($"    public global::SharpTestBench.PackedStruct<Width{totalBits}> Struct {{ get; }}");
        foreach (var (fName, bits) in fields)
            sb.AppendLine($"    public global::SharpTestBench.PackedField<Width{totalBits}, Width{bits}> {fName} {{ get; }}");
        sb.AppendLine($"    public {name}View(global::SharpTestBench.Signal<Width{totalBits}> signal)");
        sb.AppendLine("    {");
        sb.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(signal);");
        sb.AppendLine($"        Struct = signal.Struct(Layout);");
        foreach (var (fName, bits) in fields)
            sb.AppendLine($"        this.{fName} = Struct.Field<Width{bits}>(\"{fName}\");");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine("}");
        context.AddSource($"{ns}.{name}.PackedStruct.g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
    }
}
