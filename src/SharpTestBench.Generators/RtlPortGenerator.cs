using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace SharpTestBench.Generators;

/// <summary>
/// Incremental Roslyn source generator that parses Verilog (<c>.v</c>), SystemVerilog (<c>.sv</c>),
/// and VHDL (<c>.vhd</c>, <c>.vhdl</c>) <c>AdditionalFiles</c> directly to emit compile-time
/// width-checked C# DUT binding classes and direct Verilator/VeloSim port schemas.
/// </summary>
[Generator]
public sealed class RtlPortGenerator : IIncrementalGenerator
{
    static readonly DiagnosticDescriptor InvalidRtl = new(
        "STBGEN003",
        "Invalid HDL port specification",
        "{0}",
        "SharpTestBench",
        DiagnosticSeverity.Error,
        true);

    /// <summary>Registers incremental RTL port generation for <c>.sv</c>, <c>.v</c>, <c>.vhd</c>, and <c>.vhdl</c> files.</summary>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var files = context.AdditionalTextsProvider.Where(f =>
            f.Path.EndsWith(".sv", StringComparison.OrdinalIgnoreCase) ||
            f.Path.EndsWith(".v", StringComparison.OrdinalIgnoreCase) ||
            f.Path.EndsWith(".vhd", StringComparison.OrdinalIgnoreCase) ||
            f.Path.EndsWith(".vhdl", StringComparison.OrdinalIgnoreCase));

        var contents = files.Select((f, ct) => (f.Path, Text: f.GetText(ct)?.ToString() ?? string.Empty));
        context.RegisterSourceOutput(contents, static (spc, item) => Generate(spc, item.Path, item.Text));
    }

    sealed class RtlParam(string name, long value)
    {
        public string Name { get; } = name;
        public long Value { get; } = value;
    }

    sealed class RtlPort(string name, string direction, int width, bool isSigned)
    {
        public string Name { get; } = name;
        public string Direction { get; } = direction;
        public int Width { get; } = width;
        public bool IsSigned { get; } = isSigned;
    }

    sealed class RtlModule(string ns, string name, List<RtlParam> parameters, List<RtlPort> ports)
    {
        public string Namespace { get; } = ns;
        public string Name { get; } = name;
        public List<RtlParam> Parameters { get; } = parameters;
        public List<RtlPort> Ports { get; } = ports;
    }

    static void Generate(SourceProductionContext context, string path, string text)
    {
        try
        {
            var module = path.EndsWith(".vhd", StringComparison.OrdinalIgnoreCase) ||
                         path.EndsWith(".vhdl", StringComparison.OrdinalIgnoreCase)
                ? ParseVhdlEntity(text)
                : ParseVerilogModule(text);

            ValidateModule(module);
            EmitModule(context, module);
        }
        catch (Exception ex)
        {
            context.ReportDiagnostic(Diagnostic.Create(InvalidRtl, Location.None, $"{Path.GetFileName(path)}: {ex.Message}"));
        }
    }

    static string ExtractNamespaceHint(string text)
    {
        var m = Regex.Match(text, @"(?://|--)\s*stb:namespace\s*=\s*([A-Za-z_][A-Za-z0-9_.]*)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : "SharpTestBench.GeneratedRtl";
    }

    static string StripVerilogComments(string text)
    {
        text = Regex.Replace(text, @"/\*.*?\*/", " ", RegexOptions.Singleline);
        text = Regex.Replace(text, @"//[^\r\n]*", string.Empty);
        return text;
    }

    static RtlModule ParseVerilogModule(string raw)
    {
        string ns = ExtractNamespaceHint(raw);
        string text = StripVerilogComments(raw);
        var headerMatch = Regex.Match(text, @"\bmodule\s+([A-Za-z_][A-Za-z0-9_]*)\s*(?:#\s*\((.*?)\)\s*)?\((.*?)\)\s*;", RegexOptions.Singleline);
        if (!headerMatch.Success)
            throw new FormatException("No ANSI Verilog/SystemVerilog module header found.");

        string modName = headerMatch.Groups[1].Value;
        string paramBlock = headerMatch.Groups[2].Value;
        string portBlock = headerMatch.Groups[3].Value;

        var parameters = new List<RtlParam>();
        var env = new Dictionary<string, long>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(paramBlock))
        {
            foreach (string rawEntry in SplitTopLevel(paramBlock, ','))
            {
                string entry = rawEntry.Trim();
                if (entry.Length == 0) continue;
                var pm = Regex.Match(entry, @"(?:parameter|localparam)?\s*(?:int|integer|bit|logic)?\s*(?:signed|unsigned)?\s*(?:\[[^\]]+\])?\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.+)$");
                if (!pm.Success) continue;
                string pName = pm.Groups[1].Value;
                long val = EvalIntExpr(pm.Groups[2].Value.Trim(), env);
                env[pName] = val;
                parameters.Add(new(pName, val));
            }
        }

        var ports = new List<RtlPort>();
        string lastDir = "Input";
        int lastWidth = 1;
        bool lastSigned = false;

        foreach (string rawEntry in SplitTopLevel(portBlock, ','))
        {
            string entry = rawEntry.Trim();
            if (entry.Length == 0) continue;

            var dirMatch = Regex.Match(entry, @"^(input|output|inout)\b(.*)$", RegexOptions.Singleline);
            string rest;
            if (dirMatch.Success)
            {
                lastDir = dirMatch.Groups[1].Value switch
                {
                    "input" => "Input",
                    "output" => "Output",
                    "inout" => "InOut",
                    _ => "Input"
                };
                rest = dirMatch.Groups[2].Value.Trim();
                lastSigned = false;
                lastWidth = 1;
            }
            else
            {
                rest = entry;
            }

            // Strip optional net/type keywords (wire, reg, logic, bit, var).
            rest = Regex.Replace(rest, @"^\b(?:wire|reg|logic|bit|var)\b\s*", string.Empty);
            if (Regex.IsMatch(rest, @"^\bsigned\b"))
            {
                lastSigned = true;
                rest = Regex.Replace(rest, @"^\bsigned\b\s*", string.Empty);
            }
            else if (Regex.IsMatch(rest, @"^\bunsigned\b"))
            {
                lastSigned = false;
                rest = Regex.Replace(rest, @"^\bunsigned\b\s*", string.Empty);
            }

            var rangeMatch = Regex.Match(rest, @"^\[\s*([^:\]]+)\s*:\s*([^\]]+)\s*\]\s*(.*)$", RegexOptions.Singleline);
            if (rangeMatch.Success)
            {
                long left = EvalIntExpr(rangeMatch.Groups[1].Value.Trim(), env);
                long right = EvalIntExpr(rangeMatch.Groups[2].Value.Trim(), env);
                long w = Math.Abs(left - right) + 1;
                if (w < 1 || w > 1048576) throw new FormatException($"Port width {w} out of bounds.");
                lastWidth = (int)w;
                rest = rangeMatch.Groups[3].Value.Trim();
            }

            // Strip default value if any.
            int eq = rest.IndexOf('=');
            if (eq >= 0) rest = rest.Substring(0, eq).Trim();

            var nameMatch = Regex.Match(rest, @"^([A-Za-z_][A-Za-z0-9_]*)$");
            if (!nameMatch.Success)
                throw new FormatException($"Unsupported Verilog port declaration: '{entry}'.");

            ports.Add(new(nameMatch.Groups[1].Value, lastDir, lastWidth, lastSigned));
        }

        if (ports.Count == 0) throw new FormatException($"Module '{modName}' declares no ports.");
        return new RtlModule(ns, modName, parameters, ports);
    }

    static RtlModule ParseVhdlEntity(string raw)
    {
        string ns = ExtractNamespaceHint(raw);
        string text = Regex.Replace(raw, @"--[^\r\n]*", string.Empty);
        var entityMatch = Regex.Match(text, @"\bentity\s+([A-Za-z_][A-Za-z0-9_]*)\s+is\b(.*?)\bend\s+(?:entity\s+)?(?:[A-Za-z_][A-Za-z0-9_]*)?\s*;", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!entityMatch.Success)
            throw new FormatException("No VHDL entity declaration found.");

        string entityName = entityMatch.Groups[1].Value;
        string body = entityMatch.Groups[2].Value;

        var parameters = new List<RtlParam>();
        var env = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        string? genericBlock = ExtractBalancedBlock(body, "generic");
        if (genericBlock is not null)
        {
            foreach (string rawEntry in SplitTopLevel(genericBlock, ';'))
            {
                string entry = rawEntry.Trim();
                if (entry.Length == 0) continue;
                var gm = Regex.Match(entry, @"^([A-Za-z_][A-Za-z0-9_]*)\s*:\s*[A-Za-z0-9_]+\s*:=\s*(.+)$", RegexOptions.IgnoreCase);
                if (!gm.Success) continue;
                string gName = gm.Groups[1].Value;
                long val = EvalIntExpr(gm.Groups[2].Value.Trim(), env);
                env[gName] = val;
                parameters.Add(new(gName, val));
            }
        }

        string? portBlock = ExtractBalancedBlock(body, "port");
        if (portBlock is null) throw new FormatException($"VHDL entity '{entityName}' has no port clause.");

        var ports = new List<RtlPort>();
        foreach (string rawEntry in SplitTopLevel(portBlock, ';'))
        {
            string entry = rawEntry.Trim();
            if (entry.Length == 0) continue;
            var pm = Regex.Match(entry, @"^([A-Za-z0-9_,\s]+?)\s*:\s*(in|out|inout|buffer)\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!pm.Success) throw new FormatException($"Unsupported VHDL port declaration: '{entry}'.");

            string dir = pm.Groups[2].Value.ToLowerInvariant() switch
            {
                "in" => "Input",
                "out" or "buffer" => "Output",
                "inout" => "InOut",
                _ => "Input"
            };
            string typeSpec = pm.Groups[3].Value.Trim();
            int defaultIdx = typeSpec.IndexOf(":=", StringComparison.Ordinal);
            if (defaultIdx >= 0) typeSpec = typeSpec.Substring(0, defaultIdx).Trim();

            bool isSigned = typeSpec.StartsWith("signed", StringComparison.OrdinalIgnoreCase);
            int width = 1;
            var vecMatch = Regex.Match(typeSpec, @"^(?:std_logic_vector|std_ulogic_vector|unsigned|signed)\s*\(\s*(.+?)\s+(downto|to)\s+(.+?)\s*\)$", RegexOptions.IgnoreCase);
            if (vecMatch.Success)
            {
                long left = EvalIntExpr(vecMatch.Groups[1].Value.Trim(), env);
                long right = EvalIntExpr(vecMatch.Groups[3].Value.Trim(), env);
                long w = Math.Abs(left - right) + 1;
                if (w < 1 || w > 1048576) throw new FormatException($"VHDL port width {w} out of bounds.");
                width = (int)w;
            }
            else if (!Regex.IsMatch(typeSpec, @"^(?:std_logic|std_ulogic|bit|boolean)$", RegexOptions.IgnoreCase))
            {
                throw new FormatException($"Unsupported VHDL port type: '{typeSpec}'.");
            }

            foreach (string rawName in pm.Groups[1].Value.Split(','))
            {
                string name = rawName.Trim();
                if (name.Length > 0) ports.Add(new(name, dir, width, isSigned));
            }
        }

        if (ports.Count == 0) throw new FormatException($"VHDL entity '{entityName}' declares no ports.");
        return new RtlModule(ns, entityName, parameters, ports);
    }

    static string? ExtractBalancedBlock(string text, string keyword)
    {
        var m = Regex.Match(text, $@"\b{keyword}\s*\(", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        int start = m.Index + m.Length;
        int depth = 1;
        for (int i = start; i < text.Length; i++)
        {
            if (text[i] == '(') depth++;
            else if (text[i] == ')')
            {
                depth--;
                if (depth == 0) return text.Substring(start, i - start);
            }
        }
        throw new FormatException($"Unbalanced parentheses in VHDL {keyword} clause.");
    }

    static List<string> SplitTopLevel(string text, char separator)
    {
        var parts = new List<string>();
        int depth = 0;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}') depth--;
            else if (c == separator && depth == 0)
            {
                parts.Add(text.Substring(start, i - start));
                start = i + 1;
            }
        }
        if (start <= text.Length) parts.Add(text.Substring(start));
        return parts;
    }

    static long EvalIntExpr(string expr, Dictionary<string, long> env)
    {
        int pos = 0;
        long val = ParseAddSub(expr, ref pos, env);
        SkipWs(expr, ref pos);
        if (pos != expr.Length) throw new FormatException($"Cannot evaluate constant expression '{expr}'.");
        return val;
    }

    static long ParseAddSub(string s, ref int p, Dictionary<string, long> env)
    {
        long left = ParseMulDiv(s, ref p, env);
        while (true)
        {
            SkipWs(s, ref p);
            if (p < s.Length && s[p] == '+') { p++; left += ParseMulDiv(s, ref p, env); }
            else if (p < s.Length && s[p] == '-') { p++; left -= ParseMulDiv(s, ref p, env); }
            else return left;
        }
    }

    static long ParseMulDiv(string s, ref int p, Dictionary<string, long> env)
    {
        long left = ParsePrimary(s, ref p, env);
        while (true)
        {
            SkipWs(s, ref p);
            if (p < s.Length && s[p] == '*') { p++; left *= ParsePrimary(s, ref p, env); }
            else if (p < s.Length && s[p] == '/')
            {
                p++;
                long rhs = ParsePrimary(s, ref p, env);
                if (rhs == 0) throw new FormatException("Division by zero in RTL parameter expression.");
                left /= rhs;
            }
            else return left;
        }
    }

    static long ParsePrimary(string s, ref int p, Dictionary<string, long> env)
    {
        SkipWs(s, ref p);
        if (p < s.Length && s[p] == '(')
        {
            p++;
            long inner = ParseAddSub(s, ref p, env);
            SkipWs(s, ref p);
            if (p >= s.Length || s[p] != ')') throw new FormatException("Missing ')' in RTL expression.");
            p++;
            return inner;
        }
        if (p < s.Length && s[p] == '-') { p++; return -ParsePrimary(s, ref p, env); }
        if (p < s.Length && s[p] == '+') { p++; return ParsePrimary(s, ref p, env); }

        int start = p;
        while (p < s.Length && (char.IsLetterOrDigit(s[p]) || s[p] is '_' or '\'' or '$')) p++;
        if (p == start) throw new FormatException($"Unexpected token in RTL expression '{s}' at {p}.");
        string tok = s.Substring(start, p - start);

        if (tok.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.Parse(tok.Substring(2).Replace("_", string.Empty), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int tick = tok.IndexOf('\'');
        if (tick >= 0 && tick + 2 <= tok.Length)
        {
            char radix = char.ToLowerInvariant(tok[tick + 1]);
            string digits = tok.Substring(tick + 2).Replace("_", string.Empty);
            if (radix == 'h') return long.Parse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (radix == 'd') return long.Parse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture);
            if (radix == 'b') return Convert.ToInt64(digits, 2);
        }
        if (long.TryParse(tok.Replace("_", string.Empty), NumberStyles.Integer, CultureInfo.InvariantCulture, out long num))
            return num;
        if (env.TryGetValue(tok, out long bound))
            return bound;
        throw new FormatException($"Unknown RTL constant/parameter '{tok}'.");
    }

    static void SkipWs(string s, ref int p)
    {
        while (p < s.Length && char.IsWhiteSpace(s[p])) p++;
    }

    static void ValidateModule(RtlModule mod)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var port in mod.Ports)
        {
            if (!seen.Add(port.Name))
                throw new FormatException($"Duplicate port '{port.Name}' in module '{mod.Name}'.");
        }
    }

    static string ToPascal(string raw)
    {
        var sb = new StringBuilder();
        foreach (string part in raw.Split(new[] { '_' }, StringSplitOptions.RemoveEmptyEntries))
        {
            bool allUpper = part.All(c => !char.IsLetter(c) || char.IsUpper(c));
            for (int i = 0; i < part.Length; i++)
            {
                char c = part[i];
                sb.Append(i == 0 ? char.ToUpperInvariant(c) : (allUpper ? char.ToLowerInvariant(c) : c));
            }
        }
        return sb.Length == 0 ? "Port" : sb.ToString();
    }

    static void EmitModule(SourceProductionContext context, RtlModule mod)
    {
        string className = ToPascal(mod.Name) + "Dut";
        var distinctWidths = mod.Ports.Select(p => p.Width).Distinct().OrderBy(w => w).ToArray();
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#pragma warning disable CS1591");
        sb.AppendLine("#nullable enable");
        sb.AppendLine($"namespace {mod.Namespace}");
        sb.AppendLine("{");
        sb.AppendLine($"public sealed class {className}");
        sb.AppendLine("{");
        sb.AppendLine($"    public const string ModuleName = \"{mod.Name}\";");
        foreach (var param in mod.Parameters)
            sb.AppendLine($"    public const long Param{ToPascal(param.Name)} = {param.Value}L;");
        foreach (int w in distinctWidths)
            sb.AppendLine($"    public readonly struct Width{w} : global::SharpTestBench.IWidth {{ public static int Bits => {w}; }}");

        sb.AppendLine("    public sealed record PortSchema(string Name, global::SharpTestBench.DirectPortDirection Direction, int Width, bool IsSigned);");
        sb.AppendLine("    public static global::System.Collections.Generic.IReadOnlyList<PortSchema> Schema { get; } = new PortSchema[]");
        sb.AppendLine("    {");
        foreach (var port in mod.Ports)
            sb.AppendLine($"        new(\"{port.Name}\", global::SharpTestBench.DirectPortDirection.{port.Direction}, {port.Width}, {(port.IsSigned ? "true" : "false")}),");
        sb.AppendLine("    };");

        foreach (var port in mod.Ports)
        {
            string propName = ToPascal(port.Name);
            string sigType = port.IsSigned
                ? $"global::SharpTestBench.SignedSignal<Width{port.Width}>"
                : $"global::SharpTestBench.Signal<Width{port.Width}>";
            sb.AppendLine($"    public {sigType} {propName} {{ get; }}");
        }

        sb.AppendLine($"    public {className}(global::SharpTestBench.HdlObject root)");
        sb.AppendLine("    {");
        sb.AppendLine("        global::System.ArgumentNullException.ThrowIfNull(root);");
        foreach (var port in mod.Ports)
        {
            string propName = ToPascal(port.Name);
            string expr = port.IsSigned
                ? $"root.Child(\"{port.Name}\").Signed<Width{port.Width}>()"
                : $"root.Child(\"{port.Name}\").Signal<Width{port.Width}>()";
            sb.AppendLine($"        {propName} = {expr};");
        }
        sb.AppendLine("    }");

        // Direct Verilator / VeloSim session binder!
        sb.AppendLine($"    public sealed class DirectBindings");
        sb.AppendLine("    {");
        foreach (var port in mod.Ports)
        {
            string propName = ToPascal(port.Name);
            sb.AppendLine($"        public global::SharpTestBench.DirectPort<Width{port.Width}> {propName} {{ get; }}");
        }
        sb.AppendLine("        public DirectBindings(global::SharpTestBench.DirectSimSession session)");
        sb.AppendLine("        {");
        sb.AppendLine("            global::System.ArgumentNullException.ThrowIfNull(session);");
        foreach (var port in mod.Ports)
        {
            string propName = ToPascal(port.Name);
            sb.AppendLine($"            {propName} = session.Port<Width{port.Width}>(\"{port.Name}\");");
        }
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("    public static DirectBindings BindDirect(global::SharpTestBench.DirectSimSession session) => new(session);");
        sb.AppendLine("}");
        sb.AppendLine("}");
        context.AddSource($"{mod.Namespace}.{className}.g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
    }
}
