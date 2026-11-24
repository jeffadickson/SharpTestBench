namespace SharpTestBench;

/// <summary>A typed key for job-local state. Jobs start empty; values are not inherited.
/// Access is restricted to a StartSoon job on the simulator thread.</summary>
public sealed class SimTaskLocal<T>
{
    static SimJob Job
    {
        get
        {
            (SimRuntime.Active ?? throw new InvalidOperationException("No runtime")).CheckThread();
            return SimJob.Current ?? throw new InvalidOperationException("Task-local state requires a StartSoon job");
        }
    }

    /// <summary>Gets or sets the value associated with this key in the current job, returning <see langword="default"/> when unset.</summary>
    public T Value
    {
        get => TryGetValue(out var value) ? value : default!;
        set => Job.Locals[this] = value;
    }

    /// <summary>Attempts to retrieve the value associated with this key in the current job.</summary>
    /// <param name="value">When this method returns <see langword="true"/>, the stored value; otherwise, <see langword="default"/>.</param>
    /// <returns><see langword="true"/> if a value is present for this key in the current job; otherwise, <see langword="false"/>.</returns>
    public bool TryGetValue(out T value)
    {
        if (Job.Locals.TryGetValue(this, out var stored))
        {
            value = (T)stored!;
            return true;
        }
        value = default!;
        return false;
    }

    /// <summary>Removes any value associated with this key from the current job.</summary>
    /// <returns><see langword="true"/> if an entry was removed; otherwise, <see langword="false"/>.</returns>
    public bool Clear() => Job.Locals.Remove(this);
}
