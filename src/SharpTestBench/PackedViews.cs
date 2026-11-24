namespace SharpTestBench;
/// <summary>Explicit HDL packed dimensions, outermost first. Rightmost element is least significant.</summary>
public sealed class PackedLayout
{
    readonly HdlRange[] dimensions;
    /// <summary>Packed dimensions ordered from outermost to innermost.</summary>
    public IReadOnlyList<HdlRange> Dimensions { get; }
    /// <summary>Bit width of each packed element.</summary>
    public int ElementBits { get; }
    /// <summary>Total number of elements across all packed dimensions.</summary>
    public int ElementCount { get; }
    /// <summary>Total bit width of the packed layout.</summary>
    public int TotalBits { get; }

    /// <summary>Create a packed layout from an element bit width and one or more HDL dimensions.</summary>
    public PackedLayout(int elementBits, params HdlRange[] dimensions)
    {
        ArgumentNullException.ThrowIfNull(dimensions);
        if (elementBits < 1 || dimensions.Length == 0)
            throw new ArgumentException("Positive element width and at least one dimension required");
        this.dimensions = (HdlRange[])dimensions.Clone();
        Dimensions = Array.AsReadOnly(this.dimensions);
        ElementBits = elementBits;
        int count = 1;
        foreach (var dimension in this.dimensions)
        {
            if (dimension.IsNull)
                throw new ArgumentException("Packed signal dimensions cannot be empty");
            count = checked(count * dimension.Length);
        }

        ElementCount = count;
        TotalBits = checked(count * elementBits);
        if (TotalBits > 1048576)
            throw new ArgumentOutOfRangeException(nameof(dimensions));
    }

    /// <summary>Compute the least-significant bit offset for the specified HDL dimension indices.</summary>
    public int BitOffset(params int[] indices)
    {
        ArgumentNullException.ThrowIfNull(indices);
        if (indices.Length != dimensions.Length)
            throw new ArgumentException("Index count does not match packed rank");
        int offset = 0;
        for (int i = 0; i < indices.Length; i++)
            offset = checked(offset * dimensions[i].Length + dimensions[i].Offset(indices[i]));
        return checked((ElementCount - 1 - offset) * ElementBits);
    }
}

/// <summary>A typed field of a packed signal. Writes are whole-vector deposits composed with pending deposits.</summary>
public sealed class PackedField<Total, Field>
    where Total : struct, IWidth where Field : struct, IWidth
{
    readonly Signal<Total> signal;
    /// <summary>Zero-based least-significant bit offset of this field within the enclosing signal.</summary>
    public int BitOffset { get; }

    internal PackedField(Signal<Total> signal, int lsb)
    {
        signal.Runtime.CheckThread();
        if (lsb < 0 || Width<Field>.Bits > Width<Total>.Bits || lsb > Width<Total>.Bits - Width<Field>.Bits)
            throw new ArgumentOutOfRangeException(nameof(lsb));
        this.signal = signal;
        BitOffset = lsb;
    }

    /// <summary>Read the field's current four-state logic value.</summary>
    public LogicVector<Field> Read() => signal.Read().Slice<Field>(BitOffset);
    /// <summary>Read the field's current value as an unsigned integer.</summary>
    public UInt<Field> ReadUInt() => Read().ToUInt();
    /// <summary>Read the field's current value as a signed two's-complement integer.</summary>
    public SInt<Field> ReadSInt() => Read().ToSInt();
    /// <summary>Deposit an unsigned integer value into this field.</summary>
    public void Write(UInt<Field> value) => Write(LogicVector<Field>.From(value));
    /// <summary>Deposit a signed integer value into this field.</summary>
    public void Write(SInt<Field> value) => Write(value.RawBits);
    /// <summary>Deposit a four-state logic vector into this field, preserving other bits of the enclosing signal.</summary>
    public void Write(LogicVector<Field> value)
    {
        signal.Runtime.CheckWrite();
        string original = signal.Runtime.PendingBits(signal.Handle) ?? signal.ReadBits();
        int start = Width<Total>.Bits - BitOffset - Width<Field>.Bits;
        string merged = original[..start] + value.ToString() + original[(start + Width<Field>.Bits)..];
        signal.WriteBits(merged);
    }
}

/// <summary>Typed indexing over explicitly supplied packed HDL dimensions.</summary>
public sealed class PackedArray<Total, Element>
    where Total : struct, IWidth where Element : struct, IWidth
{
    readonly Signal<Total> signal;
    /// <summary>Packed dimension layout used to index elements of this array.</summary>
    public PackedLayout Layout { get; }

    internal PackedArray(Signal<Total> signal, HdlRange[] dimensions)
    {
        this.signal = signal;
        Layout = new(Width<Element>.Bits, dimensions);
        if (Layout.TotalBits != Width<Total>.Bits)
            throw new ArgumentException("Packed layout does not match HDL signal width");
    }

    /// <summary>Get a typed field view for the element at the specified HDL indices.</summary>
    public PackedField<Total, Element> this[params int[] indices] => signal.Field<Element>(Layout.BitOffset(indices));
}
