// SPDX-License-Identifier: MIT
// IEEE Std 1164 nine-state logic operations derived directly from IEEE Std 1164.
namespace SharpTestBench;

/// <summary>IEEE 1164 nine-state logic operations.</summary>
public static class NineState
{
    static Logic StrengthReduce(Logic value) => value switch
    {
        Logic.Zero or Logic.L => Logic.Zero,
        Logic.One or Logic.H => Logic.One,
        Logic.U => Logic.U,
        _ => Logic.X
    };

    /// <summary>Computes the nine-state logical AND of two values.</summary>
    public static Logic And(Logic a, Logic b)
    {
        var la = StrengthReduce(a);
        var lb = StrengthReduce(b);
        if (la == Logic.Zero || lb == Logic.Zero) return Logic.Zero;
        if (la == Logic.One && lb == Logic.One) return Logic.One;
        if (la == Logic.U || lb == Logic.U) return Logic.U;
        return Logic.X;
    }

    /// <summary>Computes the nine-state logical OR of two values.</summary>
    public static Logic Or(Logic a, Logic b)
    {
        var la = StrengthReduce(a);
        var lb = StrengthReduce(b);
        if (la == Logic.One || lb == Logic.One) return Logic.One;
        if (la == Logic.Zero && lb == Logic.Zero) return Logic.Zero;
        if (la == Logic.U || lb == Logic.U) return Logic.U;
        return Logic.X;
    }

    /// <summary>Computes the nine-state logical XOR of two values.</summary>
    public static Logic Xor(Logic a, Logic b)
    {
        var la = StrengthReduce(a);
        var lb = StrengthReduce(b);
        if (la == Logic.U || lb == Logic.U) return Logic.U;
        if (la == Logic.X || lb == Logic.X) return Logic.X;
        return la == lb ? Logic.Zero : Logic.One;
    }

    /// <summary>Computes the nine-state logical NOT of a value.</summary>
    public static Logic Not(Logic a) => StrengthReduce(a) switch
    {
        Logic.Zero => Logic.One,
        Logic.One => Logic.Zero,
        Logic.U => Logic.U,
        _ => Logic.X
    };
}
