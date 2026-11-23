using System.Globalization;
using System.Numerics;
using System.Text;

namespace SharpTestBench;

/// <summary>Weighted hardware-aware integer domain over fixed-width unsigned vectors <see cref="UInt{W}"/>.</summary>
/// <typeparam name="W">Compile-time bit width.</typeparam>
public sealed class BitConstraint<W> where W : struct, IWidth
{
    readonly List<(BigInteger Min, BigInteger Max, int Weight)> ranges = [];
    readonly List<Func<UInt<W>, bool>> predicates = [];
    BigInteger alignMask = BigInteger.Zero;
    bool cornerBias;
    int cornerWeight = 4;

    /// <summary>Add an inclusive value range with a relative sampling weight.</summary>
    /// <param name="min">Inclusive lower bound.</param>
    /// <param name="max">Inclusive upper bound.</param>
    /// <param name="weight">Positive selection weight.</param>
    /// <returns>This builder for fluent chaining.</returns>
    public BitConstraint<W> Range(BigInteger min, BigInteger max, int weight = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(weight, 1);
        _ = new UInt<W>(min);
        _ = new UInt<W>(max);
        if (min > max) throw new ArgumentException("Minimum bound must not exceed maximum bound.");
        ranges.Add((min, max, weight));
        return this;
    }

    /// <summary>Add a single exact value with a relative sampling weight.</summary>
    /// <param name="value">Exact unsigned value.</param>
    /// <param name="weight">Positive selection weight.</param>
    /// <returns>This builder for fluent chaining.</returns>
    public BitConstraint<W> Value(BigInteger value, int weight = 1) => Range(value, value, weight);

    /// <summary>Enforce power-of-two byte/word alignment (low <paramref name="zeroLowBits"/> bits must be zero).</summary>
    /// <param name="zeroLowBits">Number of low bits forced to zero.</param>
    /// <returns>This builder for fluent chaining.</returns>
    public BitConstraint<W> AlignedToPowerOfTwo(int zeroLowBits)
    {
        if (zeroLowBits < 0 || zeroLowBits >= Width<W>.Bits)
            throw new ArgumentOutOfRangeException(nameof(zeroLowBits));
        alignMask = (BigInteger.One << zeroLowBits) - 1;
        return this;
    }

    /// <summary>Bias sampling toward boundary corner cases (0, 1, max-1, max, powers of two).</summary>
    /// <param name="weight">Positive relative weight for corner cases.</param>
    /// <returns>This builder for fluent chaining.</returns>
    public BitConstraint<W> WithCornerBias(int weight = 4)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(weight, 1);
        cornerBias = true;
        cornerWeight = weight;
        return this;
    }

    /// <summary>Add an arbitrary predicate that every sampled value must satisfy.</summary>
    /// <param name="predicate">Constraint predicate.</param>
    /// <returns>This builder for fluent chaining.</returns>
    public BitConstraint<W> Where(Func<UInt<W>, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        predicates.Add(predicate);
        return this;
    }

    /// <summary>Sample one value satisfying all configured ranges, alignment, and predicates.</summary>
    /// <param name="random">Deterministic simulation RNG.</param>
    /// <param name="maxAttempts">Maximum rejection-sampling attempts before throwing.</param>
    /// <returns>A valid <see cref="UInt{W}"/>.</returns>
    public UInt<W> Sample(SimRandom random, int maxAttempts = 2048)
    {
        ArgumentNullException.ThrowIfNull(random);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);
        BigInteger maxVal = Width<W>.Mask;
        var activeRanges = ranges.Count > 0 ? ranges : [(BigInteger.Zero, maxVal, 1)];
        int totalWeight = activeRanges.Sum(r => r.Weight) + (cornerBias ? cornerWeight : 0);
        BigInteger[] corners = cornerBias ? BuildCorners(maxVal) : [];

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            int pick = random.Next(totalWeight);
            BigInteger raw;
            if (cornerBias && pick < cornerWeight)
            {
                raw = corners[random.Next(corners.Length)];
            }
            else
            {
                if (cornerBias) pick -= cornerWeight;
                (BigInteger min, BigInteger max, _) = activeRanges[0];
                foreach (var entry in activeRanges)
                {
                    if (pick < entry.Weight) { min = entry.Min; max = entry.Max; break; }
                    pick -= entry.Weight;
                }
                raw = SampleRange(random, min, max);
            }
            raw &= ~alignMask;
            if (raw > maxVal) raw &= maxVal;
            var candidate = new UInt<W>(raw);
            if (Matches(candidate)) return candidate;
        }

        throw new InvalidOperationException($"Constraint over UInt<{Width<W>.Bits}> could not be satisfied within {maxAttempts} attempts.");
    }

    bool Matches(UInt<W> candidate)
    {
        if (ranges.Count > 0 && !ranges.Any(r => candidate.Value >= r.Min && candidate.Value <= r.Max))
            return false;
        if ((candidate.Value & alignMask) != 0)
            return false;
        foreach (var pred in predicates)
            if (!pred(candidate)) return false;
        return true;
    }

    static BigInteger[] BuildCorners(BigInteger max)
    {
        var list = new List<BigInteger> { BigInteger.Zero, max };
        if (max >= 1) list.Add(BigInteger.One);
        if (max >= 2) list.Add(max - 1);
        int bits = Width<W>.Bits;
        if (bits >= 2)
        {
            list.Add(BigInteger.One << (bits - 1));
            list.Add((BigInteger.One << (bits - 1)) - 1);
        }
        return [.. list.Distinct()];
    }

    static BigInteger SampleRange(SimRandom random, BigInteger min, BigInteger max)
    {
        if (min == max) return min;
        BigInteger span = max - min + 1;
        if (span <= ulong.MaxValue)
        {
            ulong bound = (ulong)span;
            ulong threshold = unchecked(0UL - bound) % bound;
            ulong x;
            do { x = random.NextUInt64(); } while (x < threshold);
            return min + (x % bound);
        }

        int byteCount = span.GetByteCount(isUnsigned: true);
        var bytes = new byte[byteCount];
        for (int i = 0; i < byteCount; i += 8)
        {
            ulong word = random.NextUInt64();
            int take = Math.Min(8, byteCount - i);
            for (int b = 0; b < take; b++) bytes[i + b] = (byte)(word >> (b * 8));
        }
        BigInteger value = new(bytes, isUnsigned: true);
        return min + (value % span);
    }
}

/// <summary>Telemetry summarizing closed-loop coverage-guided generation.</summary>
/// <param name="Generated">Total transactions emitted.</param>
/// <param name="CandidatesEvaluated">Total raw candidate samples drawn across all generations.</param>
/// <param name="TargetedHits">Generations that hit at least one previously uncovered coverage bin.</param>
/// <param name="CoveragePercent">Final coverage percentage of the guided coverage point.</param>
public sealed record CoverageGuidanceStats(int Generated, int CandidatesEvaluated, int TargetedHits, double CoveragePercent);

/// <summary>Closed-loop stimulus generator that biases candidate selection toward uncovered bins of a <see cref="CoveragePoint{T}"/>.</summary>
/// <typeparam name="T">Transaction type being generated and sampled.</typeparam>
public sealed class CoverageGuidedGenerator<T>
{
    readonly Func<SimRandom, T> baseGenerator;
    readonly CoveragePoint<T> point;
    readonly IReadOnlyList<(string Name, Func<T, bool> Matches)> binPredicates;
    readonly int probeBudget;
    int generated;
    int candidatesEvaluated;
    int targetedHits;

    /// <summary>Create a coverage-guided generator wrapping a base transaction factory and target coverage bins.</summary>
    /// <param name="baseGenerator">Unbiased transaction generator.</param>
    /// <param name="point">Coverage point whose uncovered bins guide candidate selection.</param>
    /// <param name="bins">Bin definitions matching those registered on <paramref name="point"/>.</param>
    /// <param name="probeBudget">Maximum candidate probes per <see cref="Next"/> call when searching for an uncovered bin.</param>
    public CoverageGuidedGenerator(
        Func<SimRandom, T> baseGenerator,
        CoveragePoint<T> point,
        IReadOnlyList<CoverageBin<T>> bins,
        int probeBudget = 32)
    {
        ArgumentNullException.ThrowIfNull(baseGenerator);
        ArgumentNullException.ThrowIfNull(point);
        ArgumentNullException.ThrowIfNull(bins);
        ArgumentOutOfRangeException.ThrowIfLessThan(probeBudget, 1);
        this.baseGenerator = baseGenerator;
        this.point = point;
        this.probeBudget = probeBudget;
        binPredicates = bins.Select(b => (b.Name, b.Matches)).ToArray();
    }

    /// <summary>Generate the next transaction, preferring candidates that hit currently uncovered coverage bins.</summary>
    /// <param name="random">Deterministic simulation RNG.</param>
    /// <returns>Selected transaction (caller still samples into coverage after DUT execution if desired).</returns>
    public T Next(SimRandom random)
    {
        ArgumentNullException.ThrowIfNull(random);
        var snapshot = point.Snapshot();
        var uncovered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bin in snapshot.Bins)
            if (!bin.Covered) uncovered.Add(bin.Name);

        generated++;
        if (uncovered.Count == 0)
        {
            candidatesEvaluated++;
            return baseGenerator(random);
        }

        T fallback = default!;
        bool hasFallback = false;
        for (int attempt = 0; attempt < probeBudget; attempt++)
        {
            var candidate = baseGenerator(random);
            candidatesEvaluated++;
            if (!hasFallback) { fallback = candidate; hasFallback = true; }
            foreach (var (name, matches) in binPredicates)
            {
                if (uncovered.Contains(name) && matches(candidate))
                {
                    targetedHits++;
                    return candidate;
                }
            }
        }
        return fallback;
    }

    /// <summary>Return current guidance statistics and coverage percentage.</summary>
    public CoverageGuidanceStats Stats => new(generated, candidatesEvaluated, targetedHits, point.Snapshot().Percent);
}

/// <summary>Result of delta-debugging a failing hardware transaction sequence.</summary>
/// <typeparam name="T">Transaction element type.</typeparam>
/// <param name="OriginalLength">Length of the initial failing sequence.</param>
/// <param name="MinimalSequence">Shortest sequence found that still reproduces the failure.</param>
/// <param name="Evaluations">Total failure-oracle invocations performed during shrinking.</param>
public sealed record ShrinkResult<T>(int OriginalLength, IReadOnlyList<T> MinimalSequence, int Evaluations);

/// <summary>Deterministic delta-debugging (<c>ddmin</c>) sequence shrinker and standalone C# reproducer formatter.</summary>
public static class SequenceShrinker
{
    /// <summary>Shrink a failing sequence to a minimal 1-minimal failing subsequence via deterministic delta debugging.</summary>
    /// <typeparam name="T">Transaction element type.</typeparam>
    /// <param name="failingSequence">Initial sequence known to fail.</param>
    /// <param name="reproducesFailure">Async oracle returning true when the supplied sequence still triggers the target failure.</param>
    /// <param name="simplifyElement">Optional per-element simplifier proposing simpler candidate values for each surviving step.</param>
    /// <param name="maxEvaluations">Hard cap on oracle invocations.</param>
    /// <returns>Shrunk sequence and evaluation telemetry.</returns>
    public static async Task<ShrinkResult<T>> ShrinkAsync<T>(
        IReadOnlyList<T> failingSequence,
        Func<IReadOnlyList<T>, Task<bool>> reproducesFailure,
        Func<T, IEnumerable<T>>? simplifyElement = null,
        int maxEvaluations = 512)
    {
        ArgumentNullException.ThrowIfNull(failingSequence);
        ArgumentNullException.ThrowIfNull(reproducesFailure);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEvaluations, 1);

        var current = failingSequence.ToList();
        int evals = 0;
        if (current.Count == 0) return new(0, current, 0);

        async Task<bool> CheckAsync(IReadOnlyList<T> candidate)
        {
            if (evals >= maxEvaluations) return false;
            evals++;
            return await reproducesFailure(candidate).ConfigureAwait(false);
        }

        // Standard Zeller ddmin loop: bisect chunks first, then complements, tightening granularity until 1-minimal.
        int n = 2;
        while (current.Count >= 2 && evals < maxEvaluations)
        {
            int chunkSize = (current.Count + n - 1) / n;
            bool reduced = false;

            // Phase 1: test individual subsets (fast reduction when failure is localized).
            for (int start = 0; start < current.Count && evals < maxEvaluations; start += chunkSize)
            {
                int len = Math.Min(chunkSize, current.Count - start);
                var subset = current.GetRange(start, len);
                if (subset.Count < current.Count && await CheckAsync(subset).ConfigureAwait(false))
                {
                    current = subset;
                    n = 2;
                    reduced = true;
                    break;
                }
            }
            if (reduced) continue;

            // Phase 2: test complements (removing one chunk at a time).
            for (int start = 0; start < current.Count && evals < maxEvaluations; start += chunkSize)
            {
                int len = Math.Min(chunkSize, current.Count - start);
                var complement = new List<T>(current.Count - len);
                complement.AddRange(current.Take(start));
                complement.AddRange(current.Skip(start + len));
                if (complement.Count > 0 && await CheckAsync(complement).ConfigureAwait(false))
                {
                    current = complement;
                    n = Math.Max(n - 1, 2);
                    reduced = true;
                    break;
                }
            }
            if (reduced) continue;

            if (n >= current.Count) break;
            n = Math.Min(current.Count, n * 2);
        }

        // Phase 3: optional per-element simplification (e.g., shrinking payloads/addresses toward 0).
        if (simplifyElement is not null)
        {
            for (int i = 0; i < current.Count && evals < maxEvaluations; i++)
            {
                foreach (var simpler in simplifyElement(current[i]))
                {
                    if (evals >= maxEvaluations) break;
                    var trial = new List<T>(current) { [i] = simpler };
                    if (await CheckAsync(trial).ConfigureAwait(false))
                    {
                        current = trial;
                        break;
                    }
                }
            }
        }

        return new(failingSequence.Count, current, evals);
    }

    /// <summary>Format a standalone copy-pasteable C# <c>[SimTest]</c> reproducer for a shrunk failing sequence.</summary>
    /// <typeparam name="T">Transaction element type.</typeparam>
    /// <param name="testName">Method name for the emitted test.</param>
    /// <param name="seed">Original seed that discovered the failure.</param>
    /// <param name="sequence">Minimized transaction sequence.</param>
    /// <param name="formatStep">Formatter producing valid C# expression text for one transaction.</param>
    /// <returns>Formatted C# source snippet.</returns>
    public static string FormatReproducer<T>(string testName, ulong seed, IReadOnlyList<T> sequence, Func<T, string> formatStep)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(testName);
        ArgumentNullException.ThrowIfNull(sequence);
        ArgumentNullException.ThrowIfNull(formatStep);
        var sb = new StringBuilder();
        sb.AppendLine($"// Auto-minimized SharpTestBench reproducer (origin seed: {seed.ToString(CultureInfo.InvariantCulture)}, steps: {sequence.Count})");
        sb.AppendLine("[SimTest]");
        sb.AppendLine($"public static async Task {testName}(TestContext ctx)");
        sb.AppendLine("{");
        sb.AppendLine("    var steps = new[]");
        sb.AppendLine("    {");
        foreach (var step in sequence)
            sb.Append("        ").Append(formatStep(step)).AppendLine(",");
        sb.AppendLine("    };");
        sb.AppendLine("    await ReplayAsync(ctx, steps);");
        sb.AppendLine("}");
        return sb.ToString();
    }
}
