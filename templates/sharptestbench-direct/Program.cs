using SharpTestBench;
using SharpTestBench.TestingPlatform;

return await SharpTestBenchTestingExtensions.RunAsync(args, typeof(CounterBench).Assembly);

public static class CounterBench
{
    [DirectSimTest(Backend = "velosim-direct", Seed = 1)]
    public static void ConstraintModelDemo(DirectSimTestContext ctx)
    {
        var model = new ConstraintModel();
        var cycles = model.AddVar("cycles", 8, 4, 64);
        var burst = model.AddVar("burst", 8, 1, 16);
        model.AddLessOrEqual(burst, cycles);
        var sol = model.Solve(ctx.Random);
        if (sol[burst] > sol[cycles])
            throw new InvalidOperationException("Unexpected constraint violation.");
    }
}
