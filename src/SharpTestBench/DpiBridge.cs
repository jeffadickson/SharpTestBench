using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace SharpTestBench;

/// <summary>
/// IEEE 1800 SystemVerilog DPI-C 32-bit 4-state vector chunk (<c>svLogicVecVal</c>).
/// Encoding per IEEE 1800-2017 Table H-1: <c>(a=0,b=0)=0</c>, <c>(a=1,b=0)=1</c>,
/// <c>(a=0,b=1)=Z</c>, <c>(a=1,b=1)=X</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct SvLogicVecVal(uint Aval, uint Bval)
{
    /// <summary>Creates a known two-state <see cref="SvLogicVecVal"/> chunk.</summary>
    public static SvLogicVecVal FromUInt32(uint value) => new(value, 0U);

    /// <summary>Creates an <see cref="SvLogicVecVal"/> from separate value, X, and Z masks.</summary>
    public static SvLogicVecVal FromMasks(uint valueMask, uint xMask, uint zMask)
    {
        uint b = xMask | zMask;
        uint a = (valueMask & ~b) | xMask;
        return new(a, b);
    }

    /// <summary>True when no X or Z bits are present in this 32-bit chunk.</summary>
    public bool IsKnown => Bval == 0U;

    /// <summary>Bit mask of X positions (<c>a=1, b=1</c>).</summary>
    public uint UnknownMask => Aval & Bval;

    /// <summary>Bit mask of Z positions (<c>a=0, b=1</c>).</summary>
    public uint HighZMask => ~Aval & Bval;

    /// <summary>Known 1-bit mask (<c>a=1, b=0</c>).</summary>
    public uint KnownOneMask => Aval & ~Bval;
}

/// <summary>
/// Helpers for bidirectional SystemVerilog DPI-C interoperability with NativeAOT-compiled
/// C# golden models, scoreboards, and stimulus generators (<c>[UnmanagedCallersOnly]</c>).
/// </summary>
public static class DpiBridge
{
    /// <summary>Converts a <see cref="DirectWord64"/> (up to 64 bits) into 1 or 2 IEEE 1800 <see cref="SvLogicVecVal"/> chunks.</summary>
    public static void ToSvLogicVec(DirectWord64 word, Span<SvLogicVecVal> destination)
    {
        int chunks = (word.Width + 31) / 32;
        if (destination.Length < chunks)
            throw new ArgumentException($"Destination span requires at least {chunks} svLogicVecVal chunk(s).", nameof(destination));

        ulong m = word.Mask;
        ulong v = word.Value & m;
        ulong x = word.Unknown & m;
        ulong z = word.HighZ & m;

        destination[0] = SvLogicVecVal.FromMasks((uint)v, (uint)x, (uint)z);
        if (chunks > 1)
            destination[1] = SvLogicVecVal.FromMasks((uint)(v >> 32), (uint)(x >> 32), (uint)(z >> 32));
    }

    /// <summary>Converts 1 or 2 IEEE 1800 <see cref="SvLogicVecVal"/> chunks into a <see cref="DirectWord64"/>.</summary>
    public static DirectWord64 FromSvLogicVec(ReadOnlySpan<SvLogicVecVal> source, int width)
    {
        if (width < 1 || width > 64) throw new ArgumentOutOfRangeException(nameof(width));
        int chunks = (width + 31) / 32;
        if (source.Length < chunks)
            throw new ArgumentException($"Source span requires at least {chunks} svLogicVecVal chunk(s).", nameof(source));

        ulong v = source[0].KnownOneMask;
        ulong x = source[0].UnknownMask;
        ulong z = source[0].HighZMask;
        if (chunks > 1)
        {
            v |= ((ulong)source[1].KnownOneMask) << 32;
            x |= ((ulong)source[1].UnknownMask) << 32;
            z |= ((ulong)source[1].HighZMask) << 32;
        }
        ulong mask = width == 64 ? ulong.MaxValue : (1UL << width) - 1UL;
        return new(v & mask, x & mask, z & mask, width);
    }

    /// <summary>Converts a <see cref="LogicVector{W}"/> into an IEEE 1800 <see cref="SvLogicVecVal"/> array.</summary>
    public static SvLogicVecVal[] ToSvLogicVec<W>(LogicVector<W> vector) where W : struct, IWidth
    {
        int bits = Width<W>.Bits;
        int chunks = (bits + 31) / 32;
        BigInteger pureX = vector.Unknown & ~vector.HighZ;
        var result = new SvLogicVecVal[chunks];
        for (int i = 0; i < chunks; i++)
        {
            int shift = i * 32;
            uint v = (uint)((vector.Value >> shift) & 0xFFFFFFFF);
            uint x = (uint)((pureX >> shift) & 0xFFFFFFFF);
            uint z = (uint)((vector.HighZ >> shift) & 0xFFFFFFFF);
            result[i] = SvLogicVecVal.FromMasks(v, x, z);
        }
        return result;
    }

    /// <summary>Converts an IEEE 1800 <see cref="SvLogicVecVal"/> span into a typed <see cref="LogicVector{W}"/>.</summary>
    public static LogicVector<W> FromSvLogicVec<W>(ReadOnlySpan<SvLogicVecVal> source) where W : struct, IWidth
    {
        int bits = Width<W>.Bits;
        int chunks = (bits + 31) / 32;
        if (source.Length < chunks)
            throw new ArgumentException($"Expected at least {chunks} svLogicVecVal chunk(s) for {bits}-bit vector.");
        BigInteger v = BigInteger.Zero, unk = BigInteger.Zero, z = BigInteger.Zero;
        for (int i = chunks - 1; i >= 0; i--)
        {
            v = (v << 32) | source[i].KnownOneMask;
            unk = (unk << 32) | source[i].Bval; // Bval = X | Z
            z = (z << 32) | source[i].HighZMask;
        }
        return new LogicVector<W>(v & Width<W>.Mask, unk & Width<W>.Mask, z & Width<W>.Mask);
    }

    /// <summary>
    /// Scans <paramref name="exportedType"/> for static methods decorated with
    /// <see cref="UnmanagedCallersOnlyAttribute"/> and emits matching SystemVerilog <c>import "DPI-C"</c> declarations.
    /// </summary>
    public static string GenerateSystemVerilogImports(Type exportedType)
    {
        ArgumentNullException.ThrowIfNull(exportedType);
        var sb = new StringBuilder();
        sb.AppendLine($"// Auto-generated SystemVerilog DPI-C imports for {exportedType.FullName}");
        foreach (var method in exportedType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            var attr = method.GetCustomAttribute<UnmanagedCallersOnlyAttribute>();
            if (attr is null || string.IsNullOrWhiteSpace(attr.EntryPoint)) continue;
            string retType = MapSvType(method.ReturnType);
            var paramDecls = method.GetParameters().Select(p => $"input {MapSvType(p.ParameterType)} {p.Name}");
            sb.AppendLine($"import \"DPI-C\" function {retType} {attr.EntryPoint}({string.Join(", ", paramDecls)});");
        }
        return sb.ToString();
    }

    static string MapSvType(Type t)
    {
        if (t == typeof(void)) return "void";
        if (t == typeof(byte)) return "byte unsigned";
        if (t == typeof(sbyte)) return "byte";
        if (t == typeof(short)) return "shortint";
        if (t == typeof(ushort)) return "shortint unsigned";
        if (t == typeof(int)) return "int";
        if (t == typeof(uint)) return "int unsigned";
        if (t == typeof(long)) return "longint";
        if (t == typeof(ulong)) return "longint unsigned";
        if (t == typeof(double)) return "real";
        if (t == typeof(float)) return "shortreal";
        if (t == typeof(nint)) return "chandle";
        throw new NotSupportedException($"Unsupported DPI-C parameter/return type '{t.FullName}'.");
    }
}
