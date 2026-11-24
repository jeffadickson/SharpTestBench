using System.Diagnostics;
using System.Reflection;
using Microsoft.Testing.Platform.Builder;
using Microsoft.Testing.Platform.Capabilities.TestFramework;
using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Extensions.TestFramework;
using Microsoft.Testing.Platform.Requests;

namespace SharpTestBench.TestingPlatform;

/// <summary>Marks a static method as a SharpTestBench direct HDL test discoverable by <c>dotnet test</c> and IDE Test Explorers.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class DirectSimTestAttribute : Attribute
{
    /// <summary>Optional reason to skip this test without executing it.</summary>
    public string? Skip { get; init; }

    /// <summary>Optional deterministic RNG seed; when zero, derived from the qualified test name.</summary>
    public ulong Seed { get; init; }

    /// <summary>Optional backend label (for example <c>velosim-direct</c> or <c>verilator-direct</c>).</summary>
    public string? Backend { get; init; }

    /// <summary>Optional wall-clock timeout in milliseconds (0 disables timeout).</summary>
    public int TimeoutMs { get; init; }
}

/// <summary>Per-test execution context passed to <see cref="DirectSimTestAttribute"/> methods.</summary>
public sealed class DirectSimTestContext
{
    /// <summary>Qualified test identifier.</summary>
    public string TestName { get; }

    /// <summary>Deterministic seed for this test invocation.</summary>
    public ulong Seed { get; }

    /// <summary>Seeded pseudo-random generator for constrained stimulus.</summary>
    public Random Random { get; }

    /// <summary>Cancellation token tied to the <c>dotnet test</c> run and optional test timeout.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>Creates a test context for <paramref name="testName"/> and <paramref name="seed"/>.</summary>
    public DirectSimTestContext(string testName, ulong seed, CancellationToken cancellationToken)
    {
        TestName = testName;
        Seed = seed;
        Random = new Random(unchecked((int)(seed ^ (seed >> 32))));
        CancellationToken = cancellationToken;
    }

    /// <summary>Opens a <see cref="DirectSimSession"/> bound to <paramref name="model"/>.</summary>
    public DirectSimSession OpenSession(IDirectSimModel model) => new(model);
}

/// <summary>Descriptor for a discovered SharpTestBench direct HDL test case.</summary>
/// <param name="Uid">Stable test node UID.</param>
/// <param name="DisplayName">Human-readable test name.</param>
/// <param name="Seed">Deterministic seed.</param>
/// <param name="SkipReason">Optional skip reason.</param>
/// <param name="Backend">Optional backend tag.</param>
/// <param name="TimeoutMs">Optional timeout in milliseconds.</param>
/// <param name="Body">Async test body.</param>
public sealed record DiscoveredDirectTest(
    string Uid,
    string DisplayName,
    ulong Seed,
    string? SkipReason,
    string? Backend,
    int TimeoutMs,
    Func<DirectSimTestContext, Task> Body);

/// <summary>
/// Native <see cref="ITestFramework"/> implementation for <c>Microsoft.Testing.Platform</c>,
/// enabling <c>dotnet test</c>, Visual Studio, Rider, and VS Code Test Explorer discovery and execution
/// for SharpTestBench direct Verilator and VeloSim testbenches.
/// </summary>
public sealed class SharpTestBenchTestFramework : ITestFramework, IDataProducer
{
    readonly IReadOnlyList<DiscoveredDirectTest> tests;
    readonly int maxDegreeOfParallelism;

    /// <summary>Unique extension identifier for SharpTestBench MTP adapter.</summary>
    public string Uid => "SharpTestBench.TestingPlatform";

    /// <summary>Adapter version string.</summary>
    public string Version => "0.8.0-alpha";

    /// <summary>Human-readable framework display name.</summary>
    public string DisplayName => "SharpTestBench Direct HDL Test Framework";

    /// <summary>Framework description shown in <c>dotnet test --info</c>.</summary>
    public string Description => "Runs SharpTestBench direct Verilator and VeloSim C# HDL tests natively on Microsoft.Testing.Platform.";

    /// <summary>Data message types published by this framework.</summary>
    public Type[] DataTypesProduced => [typeof(TestNodeUpdateMessage)];

    /// <summary>Creates a test framework adapter from pre-discovered <paramref name="tests"/>.</summary>
    public SharpTestBenchTestFramework(IReadOnlyList<DiscoveredDirectTest> tests, int maxDegreeOfParallelism = 0)
    {
        this.tests = tests ?? throw new ArgumentNullException(nameof(tests));
        this.maxDegreeOfParallelism = maxDegreeOfParallelism <= 0 ? Environment.ProcessorCount : maxDegreeOfParallelism;
    }

    /// <summary>Creates a test framework adapter scanning <paramref name="assemblies"/> for <see cref="DirectSimTestAttribute"/> methods.</summary>
    public SharpTestBenchTestFramework(IEnumerable<Assembly> assemblies, int maxDegreeOfParallelism = 0)
        : this(DiscoverFromAssemblies(assemblies), maxDegreeOfParallelism) { }

    /// <summary>Always enabled when registered.</summary>
    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    /// <summary>Starts a test session.</summary>
    public Task<CreateTestSessionResult> CreateTestSessionAsync(CreateTestSessionContext context) =>
        Task.FromResult(new CreateTestSessionResult { IsSuccess = true });

    /// <summary>Closes a test session.</summary>
    public Task<CloseTestSessionResult> CloseTestSessionAsync(CloseTestSessionContext context) =>
        Task.FromResult(new CloseTestSessionResult { IsSuccess = true });

    /// <summary>Handles MTP discovery and run requests.</summary>
    public async Task ExecuteRequestAsync(ExecuteRequestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            switch (context.Request)
            {
                case DiscoverTestExecutionRequest discover:
                    await HandleDiscoverAsync(discover, context).ConfigureAwait(false);
                    break;
                case RunTestExecutionRequest run:
                    await HandleRunAsync(run, context).ConfigureAwait(false);
                    break;
                default:
                    throw new NotSupportedException($"Unsupported MTP request type: {context.Request.GetType().FullName}");
            }
        }
        finally
        {
            context.Complete();
        }
    }

    /// <summary>Scans <paramref name="assemblies"/> for public static methods annotated with <see cref="DirectSimTestAttribute"/>.</summary>
    public static IReadOnlyList<DiscoveredDirectTest> DiscoverFromAssemblies(IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        var discovered = new List<DiscoveredDirectTest>();
        foreach (var asm in assemblies.Distinct())
        {
            foreach (var type in asm.GetTypes())
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    var attr = method.GetCustomAttribute<DirectSimTestAttribute>();
                    if (attr is null) continue;
                    string uid = $"{type.FullName}.{method.Name}";
                    ulong seed = attr.Seed != 0 ? attr.Seed : ComputeFnv1a64(uid);
                    discovered.Add(new DiscoveredDirectTest(
                        uid,
                        $"{type.Name}.{method.Name}",
                        seed,
                        attr.Skip,
                        attr.Backend,
                        attr.TimeoutMs,
                        BuildInvoker(method)));
                }
            }
        }
        return discovered.OrderBy(t => t.Uid, StringComparer.Ordinal).ToList();
    }

    static Func<DirectSimTestContext, Task> BuildInvoker(MethodInfo method)
    {
        var parameters = method.GetParameters();
        bool takesCtx = parameters.Length == 1 && parameters[0].ParameterType == typeof(DirectSimTestContext);
        if (!takesCtx && parameters.Length != 0)
            throw new InvalidOperationException($"[DirectSimTest] method '{method.DeclaringType?.FullName}.{method.Name}' must take either no parameters or a single DirectSimTestContext parameter.");

        return async ctx =>
        {
            object?[] args = takesCtx ? [ctx] : [];
            object? result;
            try
            {
                result = method.Invoke(null, args);
            }
            catch (TargetInvocationException tie) when (tie.InnerException is not null)
            {
                throw tie.InnerException;
            }
            if (result is Task task) await task.ConfigureAwait(false);
            else if (result is ValueTask vt) await vt.ConfigureAwait(false);
        };
    }

    async Task HandleDiscoverAsync(DiscoverTestExecutionRequest request, ExecuteRequestContext context)
    {
        var sessionUid = request.Session.SessionUid;
        foreach (var test in FilterTests(request.Filter))
        {
            var props = new PropertyBag(
                new DiscoveredTestNodeStateProperty(),
                new TestMetadataProperty("Seed", test.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            if (!string.IsNullOrWhiteSpace(test.Backend))
                props.Add(new TestMetadataProperty("Backend", test.Backend));

            var node = new TestNode { Uid = new TestNodeUid(test.Uid), DisplayName = test.DisplayName, Properties = props };
            await context.MessageBus.PublishAsync(this, new TestNodeUpdateMessage(sessionUid, node)).ConfigureAwait(false);
        }
    }

    async Task HandleRunAsync(RunTestExecutionRequest request, ExecuteRequestContext context)
    {
        var sessionUid = request.Session.SessionUid;
        var selected = FilterTests(request.Filter).ToList();
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = maxDegreeOfParallelism,
            CancellationToken = context.CancellationToken
        };

        await Parallel.ForEachAsync(selected, options, async (test, ct) =>
        {
            var seedProp = new TestMetadataProperty("Seed", test.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(test.SkipReason))
            {
                var skipped = new TestNode
                {
                    Uid = new TestNodeUid(test.Uid),
                    DisplayName = test.DisplayName,
                    Properties = new PropertyBag(new SkippedTestNodeStateProperty(test.SkipReason), seedProp)
                };
                await context.MessageBus.PublishAsync(this, new TestNodeUpdateMessage(sessionUid, skipped)).ConfigureAwait(false);
                return;
            }

            var inProgress = new TestNode
            {
                Uid = new TestNodeUid(test.Uid),
                DisplayName = test.DisplayName,
                Properties = new PropertyBag(new InProgressTestNodeStateProperty(), seedProp)
            };
            await context.MessageBus.PublishAsync(this, new TestNodeUpdateMessage(sessionUid, inProgress)).ConfigureAwait(false);

            var start = DateTimeOffset.UtcNow;
            var sw = Stopwatch.StartNew();
            using var timeoutCts = test.TimeoutMs > 0
                ? CancellationTokenSource.CreateLinkedTokenSource(ct)
                : null;
            timeoutCts?.CancelAfter(test.TimeoutMs);
            var effectiveCt = timeoutCts?.Token ?? ct;

            IProperty outcome;
            try
            {
                var testCtx = new DirectSimTestContext(test.Uid, test.Seed, effectiveCt);
                await test.Body(testCtx).ConfigureAwait(false);
                outcome = new PassedTestNodeStateProperty();
            }
            catch (OperationCanceledException ex) when (timeoutCts is not null && timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                outcome = new TimeoutTestNodeStateProperty(ex, $"Exceeded timeout of {test.TimeoutMs} ms");
            }
            catch (Exception ex)
            {
                outcome = new FailedTestNodeStateProperty(ex, ex.Message);
            }

            sw.Stop();
            var end = DateTimeOffset.UtcNow;
            var resultProps = new PropertyBag(
                outcome,
                new TimingProperty(new TimingInfo(start, end, sw.Elapsed)),
                seedProp);
            if (!string.IsNullOrWhiteSpace(test.Backend))
                resultProps.Add(new TestMetadataProperty("Backend", test.Backend));

            var done = new TestNode { Uid = new TestNodeUid(test.Uid), DisplayName = test.DisplayName, Properties = resultProps };
            await context.MessageBus.PublishAsync(this, new TestNodeUpdateMessage(sessionUid, done)).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    IEnumerable<DiscoveredDirectTest> FilterTests(ITestExecutionFilter filter)
    {
        if (filter is TestNodeUidListFilter uidList)
        {
            var wanted = uidList.TestNodeUids.Select(u => u.Value).ToHashSet(StringComparer.Ordinal);
            return tests.Where(t => wanted.Contains(t.Uid));
        }
        return tests;
    }

    static ulong ComputeFnv1a64(string text)
    {
        ulong h = 14695981039346656037UL;
        foreach (char c in text)
        {
            h ^= c;
            h *= 1099511628211UL;
        }
        return h == 0 ? 1UL : h;
    }
}

/// <summary>Registration and entrypoint helpers for running SharpTestBench tests on <c>Microsoft.Testing.Platform</c>.</summary>
public static class SharpTestBenchTestingExtensions
{
    /// <summary>Registers <see cref="SharpTestBenchTestFramework"/> on an <see cref="ITestApplicationBuilder"/>.</summary>
    public static ITestApplicationBuilder AddSharpTestBench(
        this ITestApplicationBuilder builder,
        IEnumerable<Assembly> assemblies,
        int maxDegreeOfParallelism = 0)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var list = assemblies.ToArray();
        builder.RegisterTestFramework(
            _ => new TestFrameworkCapabilities(),
            (_, _) => new SharpTestBenchTestFramework(list, maxDegreeOfParallelism));
        return builder;
    }

    /// <summary>Builds and executes a complete <c>Microsoft.Testing.Platform</c> test application for <paramref name="assemblies"/>.</summary>
    public static async Task<int> RunAsync(string[] args, params Assembly[] assemblies)
    {
        var builder = await TestApplication.CreateBuilderAsync(args).ConfigureAwait(false);
        builder.AddSharpTestBench(assemblies);
        using var app = await builder.BuildAsync().ConfigureAwait(false);
        return await app.RunAsync().ConfigureAwait(false);
    }
}
