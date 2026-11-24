using System.Collections;

namespace SharpTestBench;
/// <summary>Lazy, cached bindings addressed by declared HDL indices.</summary>
public sealed class HdlArray<T> : IReadOnlyCollection<T>
{
    readonly HdlObject root;
    readonly Func<HdlObject, T> convert;
    readonly Dictionary<int, T> elements = new();
    /// <summary>Declared HDL index range of the underlying array.</summary>
    public HdlRange Range { get; }

    /// <summary>Number of elements in the array.</summary>
    public int Count => Range.Length;

    /// <summary>Creates a lazy, cached view over an HDL array, memory, or generate-array object.</summary>
    /// <param name="root">Underlying HDL array object.</param>
    /// <param name="convert">Factory that converts each element handle into <typeparamref name="T"/>.</param>
    public HdlArray(HdlObject root, Func<HdlObject, T> convert)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(convert);
        if (root.Kind is not (ObjectKind.Array or ObjectKind.Memory or ObjectKind.GenerateArray))
            throw new ArgumentException("Expected HDL array");
        this.root = root;
        this.convert = convert;
        Range = root.Range;
    }

    /// <summary>Gets the element at the specified declared HDL index.</summary>
    /// <param name="index">Declared HDL index within <see cref="Range"/>.</param>
    public T this[int index]
    {
        get
        {
            root.Runtime.CheckThread();
            Range.Offset(index);
            if (!elements.TryGetValue(index, out var value))
                elements.Add(index, value = convert(root.At(index)));
            return value;
        }
    }

    /// <summary>Gets the element at the specified zero-based offset from <see cref="HdlRange.Left"/>.</summary>
    /// <param name="offset">Zero-based offset into the array.</param>
    public T ByOffset(int offset) => this[Range.Index(offset)];

    /// <summary>Enumerates all elements in declared HDL range order from left to right.</summary>
    public IEnumerator<T> GetEnumerator()
    {
        for (int i = 0; i < Count; i++)
            yield return ByOffset(i);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
