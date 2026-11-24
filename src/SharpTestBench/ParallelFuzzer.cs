using System.Collections.Concurrent;
using System.Diagnostics;

namespace SharpTestBench;

/// <summary>Configuration for <see cref="ParallelRtlFuzzer{TModel, TInput}"/>.</summary>
/// <param name="WorkerCount">Number of concurrent isolated direct-simulation workers (defaults to CPU count).</param>
/// <param name="IterationsPerWorker">Maximum stimulus sequences executed per worker.</param>
/// <param name="SequenceLength">Number of input transactions per fuzz sequence.</param>
/// <param name="MasterSeed">Deterministic root seed expanded per worker.</param>
/// <param name="ShrinkOnFailure">Whether to automatically delta-debug shrink the first failing sequence.</param>
public sealed record FuzzConfig(
    int WorkerCount = 0,
    int IterationsPerWorker = 64,
    int SequenceLength = 16,
    ulong MasterSeed = 0x57B_F022UL,
    bool ShrinkOnFailure = true);

/// <summary>Outcome of a parallel coverage-guided RTL fuzzing campaign.</summary>
/// <typeparam name="TInput">Stimulus transaction type.</typeparam>
/// <param name="TotalSequencesExecuted">Total sequences run across all workers.</param>
/// <param name="TotalCyclesExecuted">Total simulation cycles or input steps evaluated.</param>
/// <param name="UniqueCoverageBinsHit">Total distinct coverage bins discovered across all workers.</param>
/// <param name="Elapsed">Wall-clock duration of the fuzz campaign.</param>
/// <param name="FoundFailure">Whether an invariant violation or exception was discovered.</param>
/// <param name="FailureMessage">Diagnostic error message when <paramref name="FoundFailure"/> is true.</param>
/// <param name="OriginalFailingSequence">Unshrunk counterexample sequence on failure.</param>
/// <param name="MinimizedFailingSequence">1-minimal shrunk counterexample when shrinking succeeded.</param>
/// <param name="ReproducerCode">Formatted C# reproducer snippet for the minimized failure.</param>
public sealed record FuzzReport<TInput>(
    long TotalSequencesExecuted,
    long TotalCyclesExecuted,
    int UniqueCoverageBinsHit,
    TimeSpan Elapsed,
    bool FoundFailure,
    string? FailureMessage,
    IReadOnlyList<TInput>? OriginalFailingSequence,
    IReadOnlyList<TInput>? MinimizedFailingSequence,
    string? ReproducerCode);

/// <summary>
/// Coverage-guided parallel multi-core RTL fuzzer combining isolated <see cref="DirectSimSession"/>
/// workers (Direct Verilator or VeloSim), checkpointed reset states, cross-worker coverage corpus
/// sharing, and automatic deterministic delta-debugging shrinking via <see cref="SequenceShrinker"/>.
/// </summary>
/// <typeparam name="TModel">Direct simulator model type implementing <see cref="IDirectSimModel"/>.</typeparam>
/// <typeparam name="TInput">Stimulus item type.</typeparam>
public sealed class ParallelRtlFuzzer<TModel, TInput> where TModel : IDirectSimModel
{
    readonly Func<int, TModel> modelFactory;
    readonly Func<Random, TInput> randomInput;
    readonly Func<Random, TInput, TInput> mutateInput;
    readonly Func<DirectSimSession, TInput, IEnumerable<string>> applyAndCollectBins;
    readonly Action<DirectSimSession>? resetModel;

    /// <summary>Creates a parallel coverage-guided RTL fuzzer.</summary>
    /// <param name="modelFactory">Creates an isolated direct model instance for each worker.</param>
    /// <param name="randomInput">Generates a fresh randomized transaction.</param>
    /// <param name="mutateInput">Mutates an existing corpus transaction to explore adjacent RTL states.</param>
    /// <param name="applyAndCollectBins">Applies one transaction to the DUT, checks invariants (throwing on bug), and returns coverage bin labels hit.</param>
    /// <param name="resetModel">Optional post-creation reset routine run once before taking the worker's base checkpoint (or before each sequence when checkpoints are unavailable).</param>
    public ParallelRtlFuzzer(
        Func<int, TModel> modelFactory,
        Func<Random, TInput> randomInput,
        Func<Random, TInput, TInput> mutateInput,
        Func<DirectSimSession, TInput, IEnumerable<string>> applyAndCollectBins,
        Action<DirectSimSession>? resetModel = null)
    {
        this.modelFactory = modelFactory ?? throw new ArgumentNullException(nameof(modelFactory));
        this.randomInput = randomInput ?? throw new ArgumentNullException(nameof(randomInput));
        this.mutateInput = mutateInput ?? throw new ArgumentNullException(nameof(mutateInput));
        this.applyAndCollectBins = applyAndCollectBins ?? throw new ArgumentNullException(nameof(applyAndCollectBins));
        this.resetModel = resetModel;
    }

    /// <summary>Executes the parallel multi-core fuzzing campaign and automatically shrinks the first failure found.</summary>
    public async Task<FuzzReport<TInput>> RunAsync(FuzzConfig? config = null, CancellationToken ct = default)
    {
        config ??= new FuzzConfig();
        int workers = config.WorkerCount > 0 ? config.WorkerCount : Math.Max(1, Environment.ProcessorCount);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.IterationsPerWorker, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.SequenceLength, 1);

        var sw = Stopwatch.StartNew();
        var globalBins = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var corpus = new ConcurrentBag<TInput[]>();
        long totalSequences = 0;
        long totalSteps = 0;

        using var stopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        object failureGate = new();
        TInput[]? failingSeq = null;
        string? failureMsg = null;

        var tasks = new Task[workers];
        for (int w = 0; w < workers; w++)
        {
            int workerId = w;
            tasks[w] = Task.Run(() =>
            {
                var rng = new Random(unchecked((int)((config.MasterSeed ^ ((ulong)workerId * 0x9E3779B97F4A7C15UL)) & 0x7FFFFFFFUL)));
                using var session = new DirectSimSession(modelFactory(workerId));
                resetModel?.Invoke(session);
                var ckptMgr = session.CreateCheckpointManager();
                using var baseCkpt = ckptMgr.IsSupported ? ckptMgr.Save($"fuzz-base-{workerId}") : null;

                for (int iter = 0; iter < config.IterationsPerWorker && !stopCts.IsCancellationRequested; iter++)
                {
                    if (baseCkpt is not null) baseCkpt.Restore();
                    else resetModel?.Invoke(session);

                    var seq = BuildSequence(rng, config.SequenceLength, corpus);
                    bool discoveredNewBin = false;
                    Interlocked.Increment(ref totalSequences);

                    for (int step = 0; step < seq.Length; step++)
                    {
                        Interlocked.Increment(ref totalSteps);
                        try
                        {
                            foreach (string bin in applyAndCollectBins(session, seq[step]))
                            {
                                if (globalBins.TryAdd(bin, 0))
                                    discoveredNewBin = true;
                            }
                        }
                        catch (Exception ex)
                        {
                            lock (failureGate)
                            {
                                if (failingSeq is null)
                                {
                                    failingSeq = seq[..(step + 1)];
                                    failureMsg = ex.Message;
                                    stopCts.Cancel();
                                }
                            }
                            return;
                        }
                    }

                    if (discoveredNewBin)
                        corpus.Add(seq);
                }
            }, CancellationToken.None);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);

        IReadOnlyList<TInput>? minimized = null;
        string? reproducer = null;
        if (failingSeq is not null && config.ShrinkOnFailure)
        {
            var shrunk = await SequenceShrinker.ShrinkAsync(
                failingSeq,
                candidate =>
                {
                    using var session = new DirectSimSession(modelFactory(0));
                    resetModel?.Invoke(session);
                    try
                    {
                        foreach (var item in candidate)
                            foreach (var _ in applyAndCollectBins(session, item)) { }
                        return Task.FromResult(false);
                    }
                    catch
                    {
                        return Task.FromResult(true);
                    }
                }).ConfigureAwait(false);
            minimized = shrunk.MinimalSequence;
            reproducer = SequenceShrinker.FormatReproducer("MinimizedFuzzReproducer", config.MasterSeed, minimized, item => item?.ToString() ?? "default");
        }

        sw.Stop();
        return new FuzzReport<TInput>(
            totalSequences,
            totalSteps,
            globalBins.Count,
            sw.Elapsed,
            failingSeq is not null,
            failureMsg,
            failingSeq,
            minimized ?? failingSeq,
            reproducer);
    }

    TInput[] BuildSequence(Random rng, int length, ConcurrentBag<TInput[]> corpus)
    {
        var seq = new TInput[length];
        if (!corpus.IsEmpty && rng.NextDouble() < 0.65 && corpus.TryPeek(out var parent))
        {
            for (int i = 0; i < length; i++)
            {
                var baseItem = i < parent.Length ? parent[i] : randomInput(rng);
                seq[i] = rng.NextDouble() < 0.35 ? mutateInput(rng, baseItem) : baseItem;
            }
            return seq;
        }
        for (int i = 0; i < length; i++)
            seq[i] = randomInput(rng);
        return seq;
    }
}
