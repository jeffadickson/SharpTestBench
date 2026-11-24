using System.Collections.Frozen;

namespace SharpTestBench;
/// <summary>Native HDL integer / enumeration access, not a fabricated packed width.</summary>
public sealed class IntegerSignal : HdlObject
{
    internal IntegerSignal(SimRuntime runtime, nint handle) : base(runtime, handle)
    {
        if (Kind is not (ObjectKind.Integer or ObjectKind.Enum))
            throw new ArgumentException("Expected HDL integer or enumeration");
    }

    /// <summary>Reads the current integer value of the signal.</summary>
    public long Read()
    {
        Runtime.CheckThread();
        return Native.gpi_get_signal_value_long(Handle);
    }

    // The pinned GPI setter accepts int32 even where the native getter uses C long.
    /// <summary>Schedules a write of an integer value to the signal.</summary>
    /// <param name="value">32-bit integer value to write.</param>
    /// <param name="action">Simulator write action to apply.</param>
    public void Write(int value, WriteAction action = WriteAction.Deposit) => Runtime.Write(Handle, () => Native.gpi_set_signal_value_int(Handle, value, (int)action), action);
}

/// <summary>Maps explicit C# enum numeric values to HDL enum ordinals.</summary>
public sealed class EnumSignal<T>
    where T : struct, Enum
{
    static readonly FrozenDictionary<long, T> ByOrdinal = BuildLookup();
    static FrozenDictionary<long, T> BuildLookup()
    {
        var map = new Dictionary<long, T>();
        foreach (T value in System.Enum.GetValues<T>())
            map.TryAdd(Convert.ToInt64(value), value);
        return map.ToFrozenDictionary();
    }

    /// <summary>Underlying raw integer signal.</summary>
    public IntegerSignal Raw { get; }

    internal EnumSignal(HdlObject obj) => Raw = obj.Integer();

    /// <summary>Reads the current HDL ordinal and maps it to <typeparamref name="T"/>.</summary>
    public T Read()
    {
        long ordinal = Raw.Read();
        if (ByOrdinal.TryGetValue(ordinal, out T value))
            return value;
        throw new InvalidOperationException($"HDL ordinal {ordinal} is not defined in {typeof(T).Name}");
    }

    /// <summary>Schedules a write of a defined enum value's numeric ordinal to the signal.</summary>
    /// <param name="value">Defined <typeparamref name="T"/> value to write.</param>
    /// <param name="action">Simulator write action to apply.</param>
    public void Write(T value, WriteAction action = WriteAction.Deposit)
    {
        if (!System.Enum.IsDefined(value))
            throw new ArgumentOutOfRangeException(nameof(value));
        Raw.Write(checked((int)Convert.ToInt64(value)), action);
    }
}

/// <summary>Width-checked nine-state signal, preserving U/X/0/1/Z/W/L/H/-.</summary>
public sealed class LogicSignal<W>
    where W : struct, IWidth
{
    /// <summary>Underlying width-checked signal.</summary>
    public Signal<W> Raw { get; }

    internal LogicSignal(HdlObject obj) => Raw = obj.Signal<W>();

    /// <summary>Reads the current nine-state logic vector.</summary>
    public LogicArray Read() => Raw.ReadLogic();

    /// <summary>Schedules a write of a nine-state logic vector to the signal.</summary>
    /// <param name="value">Nine-state logic vector to write.</param>
    /// <param name="action">Simulator write action to apply.</param>
    public void Write(LogicArray value, WriteAction action = WriteAction.Deposit) => Raw.WriteBits(value.ToString(), action);
}
