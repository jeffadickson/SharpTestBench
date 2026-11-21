using System.Buffers;
using System.Numerics;

namespace SharpTestBench;

/// <summary>Linear four-state text conversion without per-bit BigInteger temporaries.</summary>
internal static class VectorText
{
    /// <summary>Decode MSB-first text into three little-endian byte planes, then copy into immutable integers.</summary>
    internal static LogicVector<W> Parse<W>(string text) where W : struct, IWidth
    {
        int n = (Width<W>.Bits + 7) / 8, length = 3 * n;
        byte[]? rented = null;
        Span<byte> bytes = length <= 1536 ? stackalloc byte[length]
            : (rented = ArrayPool<byte>.Shared.Rent(length)).AsSpan(0, length);
        try
        {
            bytes.Clear();
            Span<byte> vPlane = bytes[..n];
            Span<byte> xPlane = bytes.Slice(n, n);
            Span<byte> zPlane = bytes.Slice(2 * n, n);
            for (int pos = 0; pos < text.Length; pos++)
            {
                int bit = text.Length - 1 - pos, offset = bit >> 3;
                byte mask = (byte)(1 << (bit & 7));
                switch (text[pos])
                {
                    case '0': break;
                    case '1': vPlane[offset] |= mask; break;
                    case 'x': case 'X': xPlane[offset] |= mask; break;
                    case 'z': case 'Z': xPlane[offset] |= mask; zPlane[offset] |= mask; break;
                    default: throw new FormatException("Four-state vector accepts only 01XZ");
                }
            }
            return new(new BigInteger(vPlane, true), new BigInteger(xPlane, true), new BigInteger(zPlane, true));
        }
        finally { if (rented is not null) ArrayPool<byte>.Shared.Return(rented); }
    }

    /// <summary>Allocate the final string once; inspect each encoded byte rather than shifting arbitrary-precision values per bit.</summary>
    internal static string Format<W>(LogicVector<W> value) where W : struct, IWidth
        => string.Create(Width<W>.Bits, value, static (text, state) =>
        {
            int n = (text.Length + 7) / 8, length = 3 * n;
            byte[]? rented = null;
            Span<byte> bytes = length <= 1536 ? stackalloc byte[length]
                : (rented = ArrayPool<byte>.Shared.Rent(length)).AsSpan(0, length);
            try
            {
                bytes.Clear();
                Span<byte> vPlane = bytes[..n];
                Span<byte> xPlane = bytes.Slice(n, n);
                Span<byte> zPlane = bytes.Slice(2 * n, n);
                state.Value.TryWriteBytes(vPlane, out _, true);
                state.Unknown.TryWriteBytes(xPlane, out _, true);
                state.HighZ.TryWriteBytes(zPlane, out _, true);
                for (int bit = 0; bit < text.Length; bit++)
                {
                    int offset = bit >> 3, mask = 1 << (bit & 7);
                    text[text.Length - 1 - bit] = (zPlane[offset] & mask) != 0 ? 'Z'
                        : (xPlane[offset] & mask) != 0 ? 'X' : (vPlane[offset] & mask) != 0 ? '1' : '0';
                }
            }
            finally { if (rented is not null) ArrayPool<byte>.Shared.Return(rented); }
        });
}
