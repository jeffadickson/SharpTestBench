using System.Globalization;

namespace SharpTestBench.Tools;

internal sealed record VcdSignal(string Id, string FullName, int Width, string Kind);
internal sealed record VcdChange(ulong Time, string Value);
internal sealed record VcdWaveform(string Timescale, IReadOnlyList<VcdSignal> Signals, IReadOnlyDictionary<string, List<VcdChange>> ChangesById, ulong MaxTime);

internal sealed record VcdDivergence(ulong Time, string Signal, int Width, string LeftValue, string RightValue, bool IsXOptimism, int[] DifferingBits);
internal sealed record VcdDiffReport(
    int SchemaVersion,
    string LeftPath,
    string RightPath,
    int SharedSignals,
    int LeftOnlySignals,
    int RightOnlySignals,
    bool Divergent,
    int TotalMismatches,
    int XOptimismCount,
    int ValueMismatchCount,
    VcdDivergence? FirstDivergence,
    IReadOnlyList<VcdDivergence> Samples);

internal static class VcdParser
{
    internal static VcdWaveform ParseFile(string path) => Parse(File.ReadAllText(path));

    internal static VcdWaveform Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var signals = new List<VcdSignal>();
        var changesById = new Dictionary<string, List<VcdChange>>(StringComparer.Ordinal);
        var scopeStack = new Stack<string>();
        string timescale = "1ps";
        ulong currentTime = 0;
        ulong maxTime = 0;
        bool inDefinitions = true;
        bool readingTimescale = false;

        using var reader = new StringReader(content);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;

            if (inDefinitions)
            {
                if (readingTimescale)
                {
                    if (line.StartsWith("$end", StringComparison.Ordinal)) { readingTimescale = false; continue; }
                    timescale = line.Replace("$end", "", StringComparison.Ordinal).Trim();
                    if (line.Contains("$end", StringComparison.Ordinal)) readingTimescale = false;
                    continue;
                }
                if (line.StartsWith("$timescale", StringComparison.Ordinal))
                {
                    string rest = line["$timescale".Length..].Trim();
                    if (rest.Length > 0)
                    {
                        timescale = rest.Replace("$end", "", StringComparison.Ordinal).Trim();
                        readingTimescale = !rest.Contains("$end", StringComparison.Ordinal);
                    }
                    else readingTimescale = true;
                    continue;
                }
                if (line.StartsWith("$scope", StringComparison.Ordinal))
                {
                    var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 3) scopeStack.Push(parts[2]);
                    continue;
                }
                if (line.StartsWith("$upscope", StringComparison.Ordinal))
                {
                    if (scopeStack.Count > 0) scopeStack.Pop();
                    continue;
                }
                if (line.StartsWith("$var", StringComparison.Ordinal))
                {
                    var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    // $var <type> <size> <id> <ref> [bitselect] $end
                    if (parts.Length >= 5 && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int width))
                    {
                        string kind = parts[1];
                        string id = parts[3];
                        string reference = parts[4];
                        string prefix = scopeStack.Count > 0 ? string.Join(".", scopeStack.Reverse()) + "." : "";
                        signals.Add(new VcdSignal(id, prefix + reference, width, kind));
                        if (!changesById.ContainsKey(id)) changesById[id] = [];
                    }
                    continue;
                }
                if (line.StartsWith("$enddefinitions", StringComparison.Ordinal))
                {
                    inDefinitions = false;
                    continue;
                }
                continue;
            }

            if (line.StartsWith("$", StringComparison.Ordinal)) continue;
            if (line[0] == '#')
            {
                if (ulong.TryParse(line.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out ulong ts))
                {
                    currentTime = ts;
                    if (ts > maxTime) maxTime = ts;
                }
                continue;
            }

            if (line[0] is 'b' or 'B' or 'r' or 'R')
            {
                int space = line.IndexOf(' ');
                if (space > 1 && space + 1 < line.Length)
                {
                    string val = line[1..space].ToLowerInvariant();
                    string id = line[(space + 1)..].Trim();
                    RecordChange(changesById, id, currentTime, val);
                }
            }
            else if (line[0] is '0' or '1' or 'x' or 'X' or 'z' or 'Z' && line.Length >= 2)
            {
                string val = char.ToLowerInvariant(line[0]).ToString();
                string id = line[1..].Trim();
                RecordChange(changesById, id, currentTime, val);
            }
        }

        return new VcdWaveform(timescale, signals, changesById, maxTime);
    }

    static void RecordChange(Dictionary<string, List<VcdChange>> map, string id, ulong time, string value)
    {
        if (!map.TryGetValue(id, out var list))
            map[id] = list = [];
        if (list.Count > 0 && list[^1].Time == time)
            list[^1] = new VcdChange(time, value);
        else
            list.Add(new VcdChange(time, value));
    }

    internal static string NormalizeBits(string raw, int width)
    {
        if (width <= 0) return raw;
        if (raw.Length == width) return raw;
        if (raw.Length > width) return raw[^width..];
        char pad = raw.Length > 0 && raw[0] is 'x' or 'z' ? raw[0] : '0';
        return new string(pad, width - raw.Length) + raw;
    }

    internal static VcdDiffReport Compare(string leftPath, VcdWaveform left, string rightPath, VcdWaveform right, int maxSamples = 64)
    {
        var leftByName = left.Signals.GroupBy(s => s.FullName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var rightByName = right.Signals.GroupBy(s => s.FullName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var shared = leftByName.Keys.Intersect(rightByName.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        int leftOnly = leftByName.Count - shared.Length;
        int rightOnly = rightByName.Count - shared.Length;

        var allMismatches = new List<VcdDivergence>();
        int totalMismatches = 0;
        int xOptimismCount = 0;
        int valueMismatchCount = 0;

        foreach (string name in shared)
        {
            var ls = leftByName[name];
            var rs = rightByName[name];
            int width = Math.Max(ls.Width, rs.Width);
            var lc = left.ChangesById.TryGetValue(ls.Id, out var lList) ? lList : [];
            var rc = right.ChangesById.TryGetValue(rs.Id, out var rList) ? rList : [];

            int li = 0, ri = 0;
            string lVal = new('x', width);
            string rVal = new('x', width);

            while (li < lc.Count || ri < rc.Count)
            {
                ulong nextTime = li < lc.Count && ri < rc.Count
                    ? Math.Min(lc[li].Time, rc[ri].Time)
                    : li < lc.Count ? lc[li].Time : rc[ri].Time;

                while (li < lc.Count && lc[li].Time == nextTime)
                    lVal = NormalizeBits(lc[li++].Value, width);
                while (ri < rc.Count && rc[ri].Time == nextTime)
                    rVal = NormalizeBits(rc[ri++].Value, width);

                if (!string.Equals(lVal, rVal, StringComparison.Ordinal))
                {
                    var diffBits = new List<int>();
                    bool anyHardMismatch = false;
                    bool anyXOptimism = false;
                    for (int i = 0; i < width; i++)
                    {
                        char a = lVal[i], b = rVal[i];
                        if (a == b) continue;
                        diffBits.Add(width - 1 - i);
                        bool aUnknown = a is 'x' or 'z';
                        bool bUnknown = b is 'x' or 'z';
                        if (aUnknown != bUnknown) anyXOptimism = true;
                        else anyHardMismatch = true;
                    }
                    bool isXOpt = anyXOptimism && !anyHardMismatch;
                    totalMismatches++;
                    if (isXOpt) xOptimismCount++; else valueMismatchCount++;
                    allMismatches.Add(new VcdDivergence(nextTime, name, width, lVal, rVal, isXOpt, [.. diffBits]));
                }
            }
        }

        allMismatches.Sort((a, b) =>
        {
            int c = a.Time.CompareTo(b.Time);
            return c != 0 ? c : string.CompareOrdinal(a.Signal, b.Signal);
        });

        var first = allMismatches.Count > 0 ? allMismatches[0] : null;
        return new VcdDiffReport(
            SchemaVersion: 1,
            LeftPath: leftPath,
            RightPath: rightPath,
            SharedSignals: shared.Length,
            LeftOnlySignals: leftOnly,
            RightOnlySignals: rightOnly,
            Divergent: totalMismatches > 0,
            TotalMismatches: totalMismatches,
            XOptimismCount: xOptimismCount,
            ValueMismatchCount: valueMismatchCount,
            FirstDivergence: first,
            Samples: allMismatches.Take(maxSamples).ToArray());
    }
}
