namespace SharpTestBench;

/// <summary>Raised when a <see cref="ConstraintModel"/> has no assignment satisfying all hard constraints.</summary>
public sealed class UnsatisfiableConstraintException : InvalidOperationException
{
    /// <summary>Creates an unsatisfiable-constraint exception with the given diagnostic message.</summary>
    public UnsatisfiableConstraintException(string message) : base(message) { }
}

/// <summary>Handle to a bounded unsigned integer / bit-vector decision variable inside a <see cref="ConstraintModel"/>.</summary>
public readonly record struct BitVar(int Id, string Name, int Width, ulong Min, ulong Max);

/// <summary>Weighted preference over an inclusive subrange <c>[Min, Max]</c> of a <see cref="BitVar"/>.</summary>
public readonly record struct WeightedRange(ulong Min, ulong Max, int Weight);

/// <summary>Solved concrete assignment returned by <see cref="ConstraintModel.Solve"/>.</summary>
public sealed class ConstraintSolution
{
    readonly Dictionary<string, ulong> byName;
    readonly ulong[] byId;

    internal ConstraintSolution(ulong[] byId, Dictionary<string, ulong> byName)
    {
        this.byId = byId;
        this.byName = byName;
    }

    /// <summary>Reads the solved unsigned value of <paramref name="variable"/>.</summary>
    public ulong this[BitVar variable] => byId[variable.Id];

    /// <summary>Reads the solved unsigned value of the variable named <paramref name="name"/>.</summary>
    public ulong this[string name] => byName[name];

    /// <summary>Converts the solved value of <paramref name="variable"/> into a compile-time width-checked <see cref="UInt{W}"/>.</summary>
    public UInt<W> GetUInt<W>(BitVar variable) where W : struct, IWidth
    {
        if (variable.Width > Width<W>.Bits)
            throw new InvalidOperationException($"Variable '{variable.Name}' width {variable.Width} exceeds {Width<W>.Bits}.");
        return new UInt<W>(byId[variable.Id]);
    }
}

/// <summary>
/// Pure-C# relational bit-vector constraint solver using interval bound propagation,
/// arc-consistency tightening, weighted distribution sampling, and deterministic backtracking.
/// </summary>
public sealed class ConstraintModel
{
    readonly List<VarDef> vars = [];
    readonly Dictionary<string, int> nameToId = new(StringComparer.Ordinal);
    readonly List<ConstraintRule> hardRules = [];
    readonly List<SoftRule> softRules = [];
    readonly Dictionary<int, List<WeightedRange>> weights = [];

    /// <summary>Declares an unsigned bit-vector variable with optional inclusive bounds <c>[min, max]</c>.</summary>
    public BitVar AddVar(string name, int width, ulong min = 0, ulong? max = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (width < 1 || width > 64) throw new ArgumentOutOfRangeException(nameof(width));
        ulong widthMax = width == 64 ? ulong.MaxValue : (1UL << width) - 1UL;
        ulong hi = max ?? widthMax;
        if (hi > widthMax) throw new ArgumentOutOfRangeException(nameof(max), $"Max 0x{hi:X} exceeds {width}-bit limit.");
        if (min > hi) throw new ArgumentException($"Lower bound {min} exceeds upper bound {hi}.");
        if (nameToId.ContainsKey(name)) throw new ArgumentException($"Duplicate variable '{name}'.");

        int id = vars.Count;
        var def = new VarDef(id, name, width, min, hi);
        vars.Add(def);
        nameToId[name] = id;
        return new BitVar(id, name, width, min, hi);
    }

    /// <summary>Adds a unary alignment constraint: <c>(variable &amp; (alignment - 1)) == 0</c> for power-of-two <paramref name="alignment"/>.</summary>
    public ConstraintModel AddAligned(BitVar variable, ulong alignment)
    {
        if (alignment == 0 || (alignment & (alignment - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(alignment), "Alignment must be a positive power of two.");
        ulong mask = alignment - 1;
        vars[variable.Id].AlignmentMask |= mask;
        hardRules.Add(new([variable.Id], a => (a[variable.Id] & mask) == 0UL, $"{variable.Name} aligned to {alignment}"));
        return this;
    }

    /// <summary>Adds a unary modulo constraint: <c>(variable % divisor) == remainder</c>.</summary>
    public ConstraintModel AddModulo(BitVar variable, ulong divisor, ulong remainder = 0)
    {
        if (divisor == 0 || remainder >= divisor) throw new ArgumentOutOfRangeException(nameof(divisor));
        hardRules.Add(new([variable.Id], a => (a[variable.Id] % divisor) == remainder, $"{variable.Name} % {divisor} == {remainder}"));
        return this;
    }

    /// <summary>Adds a bitmask constraint: <c>(variable &amp; mask) == expected</c>.</summary>
    public ConstraintModel AddBitMask(BitVar variable, ulong mask, ulong expected)
    {
        if ((expected & ~mask) != 0)
            throw new ArgumentException("Expected bits outside mask can never be satisfied.");
        hardRules.Add(new([variable.Id], a => (a[variable.Id] & mask) == expected, $"({variable.Name} & 0x{mask:X}) == 0x{expected:X}"));
        return this;
    }

    /// <summary>Restricts <paramref name="variable"/> to a discrete finite allowlist of values.</summary>
    public ConstraintModel AddInSet(BitVar variable, params ulong[] allowed)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        if (allowed.Length == 0) throw new ArgumentException("Allowed set cannot be empty.");
        var set = new HashSet<ulong>(allowed);
        vars[variable.Id].ExplicitDomain = vars[variable.Id].ExplicitDomain is null
            ? set
            : new HashSet<ulong>(vars[variable.Id].ExplicitDomain!.Where(set.Contains));
        hardRules.Add(new([variable.Id], a => set.Contains(a[variable.Id]), $"{variable.Name} in set"));
        return this;
    }

    /// <summary>Adds a binary equality constraint <c>left == right</c>.</summary>
    public ConstraintModel AddEqual(BitVar left, BitVar right)
    {
        hardRules.Add(new([left.Id, right.Id], a => a[left.Id] == a[right.Id], $"{left.Name} == {right.Name}",
            Propagator: (lo, hi) =>
            {
                ulong newLo = Math.Max(lo[left.Id], lo[right.Id]);
                ulong newHi = Math.Min(hi[left.Id], hi[right.Id]);
                if (newLo > newHi) return false;
                lo[left.Id] = lo[right.Id] = newLo;
                hi[left.Id] = hi[right.Id] = newHi;
                return true;
            }));
        return this;
    }

    /// <summary>Adds a binary inequality constraint <c>left != right</c>.</summary>
    public ConstraintModel AddNotEqual(BitVar left, BitVar right)
    {
        hardRules.Add(new([left.Id, right.Id], a => a[left.Id] != a[right.Id], $"{left.Name} != {right.Name}"));
        return this;
    }

    /// <summary>Adds a relational ordering constraint <c>left &lt; right</c>.</summary>
    public ConstraintModel AddLessThan(BitVar left, BitVar right)
    {
        hardRules.Add(new([left.Id, right.Id], a => a[left.Id] < a[right.Id], $"{left.Name} < {right.Name}",
            Propagator: (lo, hi) =>
            {
                if (hi[right.Id] == 0) return false;
                hi[left.Id] = Math.Min(hi[left.Id], hi[right.Id] - 1);
                if (lo[left.Id] == ulong.MaxValue) return false;
                lo[right.Id] = Math.Max(lo[right.Id], lo[left.Id] + 1);
                return lo[left.Id] <= hi[left.Id] && lo[right.Id] <= hi[right.Id];
            }));
        return this;
    }

    /// <summary>Adds a relational ordering constraint <c>left &lt;= right</c>.</summary>
    public ConstraintModel AddLessOrEqual(BitVar left, BitVar right)
    {
        hardRules.Add(new([left.Id, right.Id], a => a[left.Id] <= a[right.Id], $"{left.Name} <= {right.Name}",
            Propagator: (lo, hi) =>
            {
                hi[left.Id] = Math.Min(hi[left.Id], hi[right.Id]);
                lo[right.Id] = Math.Max(lo[right.Id], lo[left.Id]);
                return lo[left.Id] <= hi[left.Id] && lo[right.Id] <= hi[right.Id];
            }));
        return this;
    }

    /// <summary>
    /// Adds a non-overflowing linear sum upper bound: <c>a + b &lt;= limit</c>
    /// (e.g., AXI4 4KB boundary check <c>(addr &amp; 0xFFF) + burstBytes &lt;= 4096</c>).
    /// </summary>
    public ConstraintModel AddSumLessOrEqual(BitVar a, BitVar b, ulong limit)
    {
        hardRules.Add(new([a.Id, b.Id],
            vals => vals[a.Id] <= limit && vals[b.Id] <= limit - vals[a.Id],
            $"{a.Name} + {b.Name} <= {limit}",
            Propagator: (lo, hi) =>
            {
                if (lo[a.Id] > limit || lo[b.Id] > limit) return false;
                hi[a.Id] = Math.Min(hi[a.Id], limit - lo[b.Id]);
                hi[b.Id] = Math.Min(hi[b.Id], limit - lo[a.Id]);
                return lo[a.Id] <= hi[a.Id] && lo[b.Id] <= hi[b.Id];
            }));
        return this;
    }

    /// <summary>Adds a pairwise <c>AllDifferent</c> constraint across <paramref name="variables"/>.</summary>
    public ConstraintModel AddAllDifferent(params BitVar[] variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        for (int i = 0; i < variables.Length; i++)
            for (int j = i + 1; j < variables.Length; j++)
                AddNotEqual(variables[i], variables[j]);
        return this;
    }

    /// <summary>Adds a custom hard relational predicate over the specified <paramref name="variables"/>.</summary>
    public ConstraintModel AddPredicate(string description, IReadOnlyList<BitVar> variables, Func<IReadOnlyList<ulong>, bool> predicate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(variables);
        ArgumentNullException.ThrowIfNull(predicate);
        int[] ids = [.. variables.Select(v => v.Id)];
        hardRules.Add(new(ids, vals =>
        {
            var args = new ulong[ids.Length];
            for (int i = 0; i < ids.Length; i++) args[i] = vals[ids[i]];
            return predicate(args);
        }, description));
        return this;
    }

    /// <summary>Adds an implication constraint: if <paramref name="condition"/> holds then <paramref name="consequence"/> must hold.</summary>
    public ConstraintModel AddImplication(
        string description,
        IReadOnlyList<BitVar> variables,
        Func<IReadOnlyList<ulong>, bool> condition,
        Func<IReadOnlyList<ulong>, bool> consequence) =>
        AddPredicate(description, variables, args => !condition(args) || consequence(args));

    /// <summary>Adds a weighted sampling bias toward <c>[min, max]</c> for <paramref name="variable"/>.</summary>
    public ConstraintModel AddWeight(BitVar variable, ulong min, ulong max, int weight)
    {
        if (min > max) throw new ArgumentException("Weight range min > max.");
        ArgumentOutOfRangeException.ThrowIfLessThan(weight, 1);
        if (!weights.TryGetValue(variable.Id, out var list))
            weights[variable.Id] = list = [];
        list.Add(new WeightedRange(min, max, weight));
        return this;
    }

    /// <summary>Adds a soft preference scored when ranking candidate solutions (never causes UNSAT).</summary>
    public ConstraintModel AddSoftConstraint(int bonus, IReadOnlyList<BitVar> variables, Func<IReadOnlyList<ulong>, bool> preference)
    {
        ArgumentNullException.ThrowIfNull(variables);
        ArgumentNullException.ThrowIfNull(preference);
        int[] ids = [.. variables.Select(v => v.Id)];
        softRules.Add(new(bonus, ids, vals =>
        {
            var args = new ulong[ids.Length];
            for (int i = 0; i < ids.Length; i++) args[i] = vals[ids[i]];
            return preference(args);
        }));
        return this;
    }

    /// <summary>
    /// Solves the constraint model deterministically using <paramref name="rng"/>.
    /// Throws <see cref="UnsatisfiableConstraintException"/> if no valid assignment exists within <paramref name="maxBacktracks"/>.
    /// </summary>
    public ConstraintSolution Solve(Random rng, int maxBacktracks = 50_000)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBacktracks, 1);

        int n = vars.Count;
        var baseLo = new ulong[n];
        var baseHi = new ulong[n];
        for (int i = 0; i < n; i++)
        {
            baseLo[i] = vars[i].Min;
            baseHi[i] = vars[i].Max;
            if (vars[i].ExplicitDomain is { Count: > 0 } dom)
            {
                baseLo[i] = Math.Max(baseLo[i], dom.Min());
                baseHi[i] = Math.Min(baseHi[i], dom.Max());
            }
            if (baseLo[i] > baseHi[i])
                throw new UnsatisfiableConstraintException($"Empty domain for variable '{vars[i].Name}'.");
        }

        if (!PropagateBounds(baseLo, baseHi))
            throw new UnsatisfiableConstraintException("Hard constraints are unsatisfiable after bound propagation.");

        // Order variables by smallest domain size / highest rule degree first.
        int[] order = Enumerable.Range(0, n)
            .OrderBy(i => vars[i].ExplicitDomain is { } d ? (ulong)d.Count : baseHi[i] - baseLo[i])
            .ThenByDescending(i => hardRules.Count(r => r.VarIds.Contains(i)))
            .ToArray();

        // If soft constraints exist, collect a few feasible solutions and pick the highest-scoring one.
        int candidateTarget = softRules.Count > 0 ? 8 : 1;
        ulong[]? best = null;
        int bestScore = int.MinValue;
        int totalAttempts = 0;

        for (int attempt = 0; attempt < candidateTarget; attempt++)
        {
            var lo = (ulong[])baseLo.Clone();
            var hi = (ulong[])baseHi.Clone();
            var assigned = new bool[n];
            var values = new ulong[n];
            int budget = maxBacktracks;
            if (Backtrack(0, order, lo, hi, assigned, values, rng, ref budget))
            {
                totalAttempts++;
                int score = ScoreSoft(values);
                if (best is null || score > bestScore)
                {
                    best = (ulong[])values.Clone();
                    bestScore = score;
                }
            }
            else if (attempt == 0)
            {
                throw new UnsatisfiableConstraintException("No assignment satisfied all hard constraints within backtrack budget.");
            }
        }

        if (best is null || totalAttempts == 0)
            throw new UnsatisfiableConstraintException("No assignment satisfied all hard constraints.");

        var byName = new Dictionary<string, ulong>(n, StringComparer.Ordinal);
        for (int i = 0; i < n; i++) byName[vars[i].Name] = best[i];
        return new ConstraintSolution(best, byName);
    }

    /// <summary>Generates <paramref name="count"/> deterministic solutions from this model.</summary>
    public IReadOnlyList<ConstraintSolution> SolveMany(Random rng, int count, int maxBacktracks = 50_000)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var list = new List<ConstraintSolution>(count);
        for (int i = 0; i < count; i++) list.Add(Solve(rng, maxBacktracks));
        return list;
    }

    bool PropagateBounds(ulong[] lo, ulong[] hi)
    {
        bool changed = true;
        int guard = 0;
        while (changed && guard++ < 64)
        {
            changed = false;
            for (int i = 0; i < vars.Count; i++)
            {
                ulong align = vars[i].AlignmentMask;
                if (align != 0)
                {
                    ulong alignedLo = (lo[i] + align) & ~align;
                    if (alignedLo < lo[i]) return false; // overflow
                    ulong alignedHi = hi[i] & ~align;
                    if (alignedLo > alignedHi) return false;
                    if (alignedLo != lo[i] || alignedHi != hi[i])
                    {
                        lo[i] = alignedLo;
                        hi[i] = alignedHi;
                        changed = true;
                    }
                }
            }
            foreach (var rule in hardRules)
            {
                if (rule.Propagator is null) continue;
                ulong prevSum = 0;
                for (int i = 0; i < rule.VarIds.Length; i++)
                {
                    int id = rule.VarIds[i];
                    prevSum ^= lo[id] ^ (hi[id] * 31UL);
                }
                if (!rule.Propagator(lo, hi)) return false;
                ulong nextSum = 0;
                for (int i = 0; i < rule.VarIds.Length; i++)
                {
                    int id = rule.VarIds[i];
                    nextSum ^= lo[id] ^ (hi[id] * 31UL);
                }
                if (prevSum != nextSum) changed = true;
            }
        }
        return true;
    }

    bool Backtrack(int depth, int[] order, ulong[] lo, ulong[] hi, bool[] assigned, ulong[] values, Random rng, ref int budget)
    {
        if (depth == order.Length) return true;
        if (budget <= 0) return false;

        int id = order[depth];
        var candidates = SampleCandidates(id, lo[id], hi[id], rng);
        foreach (ulong cand in candidates)
        {
            if (budget-- <= 0) return false;
            values[id] = cand;
            assigned[id] = true;

            if (!CheckAssignedRules(id, assigned, values))
            {
                assigned[id] = false;
                continue;
            }

            var nextLo = (ulong[])lo.Clone();
            var nextHi = (ulong[])hi.Clone();
            nextLo[id] = cand;
            nextHi[id] = cand;
            if (PropagateBounds(nextLo, nextHi) &&
                Backtrack(depth + 1, order, nextLo, nextHi, assigned, values, rng, ref budget))
            {
                return true;
            }
            assigned[id] = false;
        }
        return false;
    }

    bool CheckAssignedRules(int changedId, bool[] assigned, ulong[] values)
    {
        foreach (var rule in hardRules)
        {
            bool touches = false;
            bool allReady = true;
            foreach (int vid in rule.VarIds)
            {
                if (vid == changedId) touches = true;
                if (!assigned[vid]) { allReady = false; break; }
            }
            if (touches && allReady && !rule.Check(values))
                return false;
        }
        return true;
    }

    List<ulong> SampleCandidates(int varId, ulong lo, ulong hi, Random rng)
    {
        var def = vars[varId];
        var result = new List<ulong>();
        ulong align = def.AlignmentMask;
        ulong step = align + 1;

        if (def.ExplicitDomain is { } dom)
        {
            foreach (ulong v in dom)
                if (v >= lo && v <= hi && (v & align) == 0) result.Add(v);
            Shuffle(result, rng);
            return result;
        }

        ulong span = hi - lo;
        if (span / step <= 64)
        {
            ulong cur = (lo + align) & ~align;
            while (cur <= hi)
            {
                result.Add(cur);
                if (cur > ulong.MaxValue - step) break;
                cur += step;
            }
            Shuffle(result, rng);
            return result;
        }

        // Large domain: draw weighted samples + uniform samples + edge values.
        var seen = new HashSet<ulong>();
        if (weights.TryGetValue(varId, out var wList) && wList.Count > 0)
        {
            var clipped = wList
                .Select(w => (Min: Math.Max(w.Min, lo), Max: Math.Min(w.Max, hi), w.Weight))
                .Where(w => w.Min <= w.Max)
                .ToList();
            int totalWeight = clipped.Sum(c => c.Weight);
            if (totalWeight > 0)
            {
                for (int i = 0; i < 32; i++)
                {
                    int pick = rng.Next(totalWeight);
                    int acc = 0;
                    foreach (var c in clipped)
                    {
                        acc += c.Weight;
                        if (pick < acc)
                        {
                            ulong sample = RandomAligned(c.Min, c.Max, align, rng);
                            if (seen.Add(sample)) result.Add(sample);
                            break;
                        }
                    }
                }
            }
        }

        for (int i = 0; i < 48; i++)
        {
            ulong sample = RandomAligned(lo, hi, align, rng);
            if (seen.Add(sample)) result.Add(sample);
        }
        ulong alignedLo = (lo + align) & ~align;
        ulong alignedHi = hi & ~align;
        if (alignedLo <= hi && seen.Add(alignedLo)) result.Add(alignedLo);
        if (alignedHi >= lo && seen.Add(alignedHi)) result.Add(alignedHi);
        return result;
    }

    static ulong RandomAligned(ulong lo, ulong hi, ulong alignMask, Random rng)
    {
        ulong step = alignMask + 1;
        ulong first = (lo + alignMask) & ~alignMask;
        ulong last = hi & ~alignMask;
        if (first >= last) return first <= hi ? first : lo;
        ulong count = ((last - first) / step) + 1;
        ulong offset = NextUInt64(rng, count);
        return first + (offset * step);
    }

    static ulong NextUInt64(Random rng, ulong exclusiveUpper)
    {
        if (exclusiveUpper <= 1) return 0;
        Span<byte> buf = stackalloc byte[8];
        rng.NextBytes(buf);
        return BitConverter.ToUInt64(buf) % exclusiveUpper;
    }

    static void Shuffle(List<ulong> list, Random rng)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    int ScoreSoft(ulong[] values)
    {
        int score = 0;
        foreach (var soft in softRules)
            if (soft.Check(values)) score += soft.Bonus;
        return score;
    }

    sealed class VarDef(int id, string name, int width, ulong min, ulong max)
    {
        public int Id { get; } = id;
        public string Name { get; } = name;
        public int Width { get; } = width;
        public ulong Min { get; } = min;
        public ulong Max { get; } = max;
        public ulong AlignmentMask { get; set; }
        public HashSet<ulong>? ExplicitDomain { get; set; }
    }

    sealed record ConstraintRule(
        int[] VarIds,
        Func<ulong[], bool> Check,
        string Description,
        Func<ulong[], ulong[], bool>? Propagator = null);

    sealed record SoftRule(int Bonus, int[] VarIds, Func<ulong[], bool> Check);
}
