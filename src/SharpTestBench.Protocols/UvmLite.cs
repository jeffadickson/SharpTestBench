using System.Threading.Channels;

namespace SharpTestBench.Protocols;

/// <summary>
/// Ergonomic, <see cref="Channel{T}"/>-backed transaction driver (UVM-lite) decoupling
/// sequence generators from pin-level bus functional models without UVM boilerplate.
/// </summary>
/// <typeparam name="TTransaction">Transaction item type.</typeparam>
public sealed class TransactionDriver<TTransaction>
{
    readonly Channel<TTransaction> channel;
    readonly Func<TTransaction, CancellationToken, Task> drive;

    /// <summary>Total transactions completed by this driver.</summary>
    public long DrivenCount { get; private set; }

    /// <summary>Creates a transaction driver invoking <paramref name="drive"/> for each queued item.</summary>
    public TransactionDriver(Func<TTransaction, CancellationToken, Task> drive, int capacity = 64)
    {
        this.drive = drive ?? throw new ArgumentNullException(nameof(drive));
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        channel = Channel.CreateBounded<TTransaction>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
    }

    /// <summary>Enqueues a transaction for pin-level driving.</summary>
    public ValueTask EnqueueAsync(TTransaction item, CancellationToken ct = default) =>
        channel.Writer.WriteAsync(item, ct);

    /// <summary>Signals that no additional transactions will be submitted.</summary>
    public void Complete() => channel.Writer.TryComplete();

    /// <summary>Consumes and drives queued transactions until <see cref="Complete"/> is called and drained.</summary>
    public async Task RunAsync(CancellationToken ct = default)
    {
        await foreach (var item in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            await drive(item, ct).ConfigureAwait(false);
            DrivenCount++;
        }
    }
}

/// <summary>
/// Out-of-order transaction scoreboard matching expected and observed transactions by key
/// (for example AXI4 transaction IDs, TileLink source IDs, or packet sequence numbers).
/// </summary>
/// <typeparam name="TKey">Matching key type.</typeparam>
/// <typeparam name="TExpected">Expected transaction type.</typeparam>
/// <typeparam name="TActual">Observed transaction type.</typeparam>
public sealed class OutOfOrderScoreboard<TKey, TExpected, TActual> where TKey : notnull
{
    readonly Dictionary<TKey, Queue<TExpected>> expectedByKey;
    readonly Func<TExpected, TActual, bool> comparer;
    readonly List<string> mismatches = [];

    /// <summary>Total matched transactions.</summary>
    public int MatchedCount { get; private set; }

    /// <summary>Total unmatched expected transactions still pending.</summary>
    public int PendingCount => expectedByKey.Values.Sum(q => q.Count);

    /// <summary>Recorded mismatch descriptions.</summary>
    public IReadOnlyList<string> Mismatches => mismatches;

    /// <summary>Creates an out-of-order scoreboard using <paramref name="comparer"/> and optional <paramref name="keyComparer"/>.</summary>
    public OutOfOrderScoreboard(Func<TExpected, TActual, bool> comparer, IEqualityComparer<TKey>? keyComparer = null)
    {
        this.comparer = comparer ?? throw new ArgumentNullException(nameof(comparer));
        expectedByKey = new Dictionary<TKey, Queue<TExpected>>(keyComparer);
    }

    /// <summary>Records an expected transaction under <paramref name="key"/> (FIFO order preserved per key).</summary>
    public void Expect(TKey key, TExpected expected)
    {
        if (!expectedByKey.TryGetValue(key, out var queue))
            expectedByKey[key] = queue = new Queue<TExpected>();
        queue.Enqueue(expected);
    }

    /// <summary>Checks an observed transaction under <paramref name="key"/> against the oldest expected entry for that key.</summary>
    public void Observe(TKey key, TActual actual)
    {
        if (!expectedByKey.TryGetValue(key, out var queue) || queue.Count == 0)
        {
            mismatches.Add($"Unexpected transaction for key '{key}': {actual}");
            return;
        }
        var exp = queue.Dequeue();
        if (queue.Count == 0) expectedByKey.Remove(key);
        if (comparer(exp, actual)) MatchedCount++;
        else mismatches.Add($"Mismatch for key '{key}': expected={exp}, actual={actual}");
    }

    /// <summary>Throws <see cref="InvalidOperationException"/> if any mismatches occurred or expected items remain undrained.</summary>
    public void VerifyDrained()
    {
        if (mismatches.Count > 0)
            throw new InvalidOperationException("Scoreboard mismatches: " + string.Join("; ", mismatches));
        if (PendingCount > 0)
            throw new InvalidOperationException($"Scoreboard still has {PendingCount} undrained expected transaction(s).");
    }
}

/// <summary>
/// Lightweight virtual sequencer coordinating concurrent named verification sequences
/// across multiple protocol drivers with deterministic completion and error aggregation.
/// </summary>
public sealed class VirtualSequencer
{
    readonly List<(string Name, Func<CancellationToken, Task> Sequence)> sequences = [];

    /// <summary>Registers a named sequence delegate to participate in the virtual sequence run.</summary>
    public VirtualSequencer Add(string name, Func<CancellationToken, Task> sequence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(sequence);
        sequences.Add((name, sequence));
        return this;
    }

    /// <summary>Executes all registered sequences concurrently and awaits their completion.</summary>
    public async Task RunAllParallelAsync(CancellationToken ct = default)
    {
        var tasks = sequences.Select(s => RunNamedAsync(s.Name, s.Sequence, ct)).ToArray();
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    /// <summary>Executes all registered sequences sequentially in registration order.</summary>
    public async Task RunAllSequentialAsync(CancellationToken ct = default)
    {
        foreach (var (name, seq) in sequences)
            await RunNamedAsync(name, seq, ct).ConfigureAwait(false);
    }

    static async Task RunNamedAsync(string name, Func<CancellationToken, Task> seq, CancellationToken ct)
    {
        try
        {
            await seq(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Virtual sequence '{name}' failed: {ex.Message}", ex);
        }
    }
}
