//-----------------------------------------------------------------------------
// Minimal internal Dafny 4.11.0 runtime shim for SharpTestBench.Protocols.
// Adapted from DafnyRuntime.cs (Copyright by the contributors to the Dafny Project,
// SPDX-License-Identifier: MIT) with internal visibility and zero external NuGet packages.
//-----------------------------------------------------------------------------
#nullable disable
#pragma warning disable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Dafny
{
    internal class HaltException : Exception
    {
        public HaltException(object message) : base(message?.ToString()) { }
    }

    internal readonly struct Rune : IComparable, IComparable<Rune>, IEquatable<Rune>
    {
        private readonly uint _value;

        public Rune(int value) : this((uint)value) { }

        public Rune(uint value)
        {
            if (!(value < 0xD800 || (0xE000 <= value && value < 0x11_0000)))
            {
                throw new ArgumentException("Invalid Unicode scalar value.");
            }
            _value = value;
        }

        public static bool IsRune(BigInteger i) => (0 <= i && i < 0xD800) || (0xE000 <= i && i < 0x11_0000);
        public int Value => (int)_value;
        public bool Equals(Rune other) => _value == other._value;
        public override bool Equals(object obj) => obj is Rune other && Equals(other);
        public override int GetHashCode() => Value;
        public int CompareTo(Rune other) => _value.CompareTo(other._value);
        public int CompareTo(object obj)
        {
            if (obj is null) return 1;
            if (obj is Rune r) return CompareTo(r);
            throw new ArgumentException("Object is not a Rune");
        }
        public static bool operator ==(Rune a, Rune b) => a._value == b._value;
        public static bool operator !=(Rune a, Rune b) => a._value != b._value;
        public static bool operator <(Rune a, Rune b) => a._value < b._value;
        public static bool operator <=(Rune a, Rune b) => a._value <= b._value;
        public static bool operator >(Rune a, Rune b) => a._value > b._value;
        public static bool operator >=(Rune a, Rune b) => a._value >= b._value;
        public static explicit operator Rune(int i) => new Rune(i);
        public static explicit operator Rune(BigInteger i) => new Rune((uint)i);
        public static explicit operator BigInteger(Rune r) => new BigInteger(r._value);
        public override string ToString() => char.ConvertFromUtf32(Value);

        public static IEnumerable<Rune> Enumerate(string s)
        {
            for (var i = 0; i < s.Length;)
            {
                yield return new Rune(char.ConvertToUtf32(s, i));
                i += char.IsSurrogatePair(s, i) ? 2 : 1;
            }
        }
    }

    internal interface ISequence<out T> : IEnumerable<T>
    {
        long LongCount { get; }
        int Count { get; }
        T[] Elements { get; }
        T[] CloneAsArray();
        T Select(ulong index);
        T Select(long index);
        T Select(uint index);
        T Select(int index);
        T Select(BigInteger index);
        bool Contains<G>(G g);
        ISequence<T> Take(long m);
        ISequence<T> Take(ulong n);
        ISequence<T> Take(BigInteger n);
        ISequence<T> Drop(long m);
        ISequence<T> Drop(ulong n);
        ISequence<T> Drop(BigInteger n);
        ISequence<T> Subsequence(long lo, long hi);
        ISequence<T> Subsequence(long lo, ulong hi);
        ISequence<T> Subsequence(long lo, BigInteger hi);
        ISequence<T> Subsequence(ulong lo, long hi);
        ISequence<T> Subsequence(ulong lo, ulong hi);
        ISequence<T> Subsequence(ulong lo, BigInteger hi);
        ISequence<T> Subsequence(BigInteger lo, long hi);
        ISequence<T> Subsequence(BigInteger lo, ulong hi);
        ISequence<T> Subsequence(BigInteger lo, BigInteger hi);
        bool EqualsAux(ISequence<object> other);
        ISequence<U> DowncastClone<U>(Func<T, U> converter);
        string ToVerbatimString(bool asLiteral);
    }

    internal abstract class Sequence<T> : ISequence<T>
    {
        public static readonly ISequence<T> Empty = new ArraySequence<T>(Array.Empty<T>());
        private static readonly TypeDescriptor<ISequence<T>> _TYPE = new TypeDescriptor<ISequence<T>>(Empty);
        public static TypeDescriptor<ISequence<T>> _TypeDescriptor() => _TYPE;

        public static ISequence<T> Create(BigInteger length, Func<BigInteger, T> init)
        {
            var len = (int)length;
            var builder = ImmutableArray.CreateBuilder<T>(len);
            for (int i = 0; i < len; i++)
            {
                builder.Add(init(new BigInteger(i)));
            }
            return new ArraySequence<T>(builder.MoveToImmutable());
        }

        public static ISequence<T> FromArray(T[] values) => new ArraySequence<T>(values);
        public static ISequence<T> FromElements(params T[] values) => new ArraySequence<T>(values);
        public static ISequence<char> FromString(string s) => new ArraySequence<char>(s.ToCharArray());

        public ISequence<U> DowncastClone<U>(Func<T, U> converter)
        {
            if (this is ISequence<U> th) return th;
            var values = new U[LongCount];
            for (long i = 0; i < LongCount; i++)
            {
                values[i] = converter(Select(i));
            }
            return new ArraySequence<U>(values);
        }

        public static ISequence<T> Update(ISequence<T> sequence, long index, T t)
        {
            T[] tmp = sequence.CloneAsArray();
            tmp[index] = t;
            return new ArraySequence<T>(tmp);
        }
        public static ISequence<T> Update(ISequence<T> sequence, ulong index, T t) => Update(sequence, (long)index, t);
        public static ISequence<T> Update(ISequence<T> sequence, BigInteger index, T t) => Update(sequence, (long)index, t);

        public static bool EqualUntil(ISequence<T> left, ISequence<T> right, int n)
        {
            for (int i = 0; i < n; i++)
            {
                if (!Equals(left.Select(i), right.Select(i))) return false;
            }
            return true;
        }

        public static bool IsPrefixOf(ISequence<T> left, ISequence<T> right)
        {
            int n = left.Count;
            return n <= right.Count && EqualUntil(left, right, n);
        }

        public static bool IsProperPrefixOf(ISequence<T> left, ISequence<T> right)
        {
            int n = left.Count;
            return n < right.Count && EqualUntil(left, right, n);
        }

        public static ISequence<T> Concat(ISequence<T> left, ISequence<T> right)
        {
            if (left.Count == 0) return right;
            if (right.Count == 0) return left;
            return new ConcatSequence<T>(left, right);
        }

        public abstract int Count { get; }
        public long LongCount => Count;
        internal abstract ImmutableArray<T> ImmutableElements { get; }
        public T[] Elements => CloneAsArray();
        public T[] CloneAsArray() => ImmutableElements.ToArray();

        public IEnumerator<T> GetEnumerator()
        {
            foreach (var el in ImmutableElements) yield return el;
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public T Select(ulong index) => ImmutableElements[checked((int)index)];
        public T Select(long index) => ImmutableElements[checked((int)index)];
        public T Select(uint index) => ImmutableElements[checked((int)index)];
        public T Select(int index) => ImmutableElements[index];
        public T Select(BigInteger index) => ImmutableElements[(int)index];

        public bool Equals(ISequence<T> other) => ReferenceEquals(this, other) || (other != null && Count == other.Count && EqualUntil(this, other, Count));
        public override bool Equals(object other)
        {
            if (other is ISequence<T> seq) return Equals(seq);
            var th = this as ISequence<object>;
            var oth = other as ISequence<object>;
            return th != null && oth != null && oth.EqualsAux(th);
        }
        public bool EqualsAux(ISequence<object> other) => other is ISequence<T> s && Equals(s);

        public override int GetHashCode()
        {
            ImmutableArray<T> elmts = ImmutableElements;
            if (elmts.IsDefaultOrEmpty) return 0;
            var hashCode = 0;
            for (var i = 0; i < elmts.Length; i++)
            {
                hashCode = (hashCode << 3) | (hashCode >> 29) ^ Helpers.GetHashCode(elmts[i]);
            }
            return hashCode;
        }

        public override string ToString()
        {
            if (typeof(T) == typeof(char)) return string.Concat(this);
            return "[" + string.Join(", ", ImmutableElements.Select(Helpers.ToString)) + "]";
        }

        public string ToVerbatimString(bool asLiteral)
        {
            var builder = new StringBuilder();
            if (asLiteral) builder.Append('"');
            foreach (var c in this)
            {
                var rune = (Rune)(object)c;
                builder.Append(asLiteral ? Helpers.EscapeCharacter(rune) : char.ConvertFromUtf32(rune.Value));
            }
            if (asLiteral) builder.Append('"');
            return builder.ToString();
        }

        public bool Contains<G>(G g)
        {
            if (g == null || g is T)
            {
                var t = (T)(object)g;
                return ImmutableElements.Contains(t);
            }
            return false;
        }

        public ISequence<T> Take(long m) => Subsequence(0, m);
        public ISequence<T> Take(ulong n) => Take((long)n);
        public ISequence<T> Take(BigInteger n) => Take((long)n);
        public ISequence<T> Drop(long m) => Subsequence(m, Count);
        public ISequence<T> Drop(ulong n) => Drop((long)n);
        public ISequence<T> Drop(BigInteger n) => Drop((long)n);

        public ISequence<T> Subsequence(long lo, long hi)
        {
            if (lo == 0 && hi == Count) return this;
            int startingIndex = checked((int)lo);
            var length = checked((int)hi) - startingIndex;
            return new ArraySequence<T>(ImmutableArray.Create(ImmutableElements, startingIndex, length));
        }
        public ISequence<T> Subsequence(long lo, ulong hi) => Subsequence(lo, (long)hi);
        public ISequence<T> Subsequence(long lo, BigInteger hi) => Subsequence(lo, (long)hi);
        public ISequence<T> Subsequence(ulong lo, long hi) => Subsequence((long)lo, hi);
        public ISequence<T> Subsequence(ulong lo, ulong hi) => Subsequence((long)lo, (long)hi);
        public ISequence<T> Subsequence(ulong lo, BigInteger hi) => Subsequence((long)lo, (long)hi);
        public ISequence<T> Subsequence(BigInteger lo, long hi) => Subsequence((long)lo, hi);
        public ISequence<T> Subsequence(BigInteger lo, ulong hi) => Subsequence((long)lo, (long)hi);
        public ISequence<T> Subsequence(BigInteger lo, BigInteger hi) => Subsequence((long)lo, (long)hi);
    }

    internal class ArraySequence<T> : Sequence<T>
    {
        private readonly ImmutableArray<T> elmts;
        internal ArraySequence(ImmutableArray<T> ee) { elmts = ee; }
        internal ArraySequence(T[] ee) { elmts = ImmutableArray.Create(ee); }
        internal override ImmutableArray<T> ImmutableElements => elmts;
        public override int Count => elmts.Length;
    }

    internal class ConcatSequence<T> : Sequence<T>
    {
        internal volatile ISequence<T> left, right;
        internal ImmutableArray<T> elmts;
        private readonly int count;

        internal ConcatSequence(ISequence<T> left, ISequence<T> right)
        {
            this.left = left;
            this.right = right;
            this.count = left.Count + right.Count;
        }

        internal override ImmutableArray<T> ImmutableElements
        {
            get
            {
                if (elmts.IsDefault)
                {
                    elmts = ComputeElements();
                    left = null;
                    right = null;
                }
                return elmts;
            }
        }

        public override int Count => count;

        internal ImmutableArray<T> ComputeElements()
        {
            var ansBuilder = ImmutableArray.CreateBuilder<T>(count);
            var toVisit = new Stack<ISequence<T>>();
            var leftBuffer = left;
            var rightBuffer = right;
            if (left == null || right == null) return elmts;
            toVisit.Push(rightBuffer);
            toVisit.Push(leftBuffer);

            while (toVisit.Count != 0)
            {
                var seq = toVisit.Pop();
                if (seq is ConcatSequence<T> cs && cs.elmts.IsDefault)
                {
                    leftBuffer = cs.left;
                    rightBuffer = cs.right;
                    if (cs.left == null || cs.right == null)
                    {
                        toVisit.Push(cs);
                    }
                    else
                    {
                        toVisit.Push(rightBuffer);
                        toVisit.Push(leftBuffer);
                    }
                }
                else if (seq is Sequence<T> sq)
                {
                    ansBuilder.AddRange(sq.ImmutableElements);
                }
                else
                {
                    ansBuilder.AddRange(seq);
                }
            }
            return ansBuilder.MoveToImmutable();
        }
    }

    internal class TypeDescriptor<T>
    {
        private readonly T initValue;
        public TypeDescriptor(T initValue) { this.initValue = initValue; }
        public T Default() => initValue;
    }

    internal partial class Helpers
    {
        public static int GetHashCode<G>(G g) => g == null ? 1001 : g.GetHashCode();

        public static int ToIntChecked(BigInteger i, string msg)
        {
            if (i > int.MaxValue || i < int.MinValue)
                throw new HaltException((msg ?? "value out of range for a 32-bit int") + ": " + i);
            return (int)i;
        }
        public static int ToIntChecked(long i, string msg)
        {
            if (i > int.MaxValue || i < int.MinValue)
                throw new HaltException((msg ?? "value out of range for a 32-bit int") + ": " + i);
            return (int)i;
        }
        public static int ToIntChecked(int i, string msg) => i;

        public static string ToString<G>(G g)
        {
            if (g == null) return "null";
            if (g is bool b) return b ? "true" : "false";
            if (g is Rune r) return "'" + EscapeCharacter(r) + "'";
            return g.ToString();
        }

        public static string EscapeCharacter(Rune r) => r.Value switch
        {
            '\n' => "\\n",
            '\r' => "\\r",
            '\t' => "\\t",
            '\0' => "\\0",
            '\'' => "\\'",
            '\"' => "\\\"",
            '\\' => "\\\\",
            _ => r.ToString()
        };

        public static readonly TypeDescriptor<bool> BOOL = new TypeDescriptor<bool>(false);
        public static readonly TypeDescriptor<char> CHAR = new TypeDescriptor<char>('D');
        public static readonly TypeDescriptor<Rune> RUNE = new TypeDescriptor<Rune>(new Rune('D'));
        public static readonly TypeDescriptor<BigInteger> INT = new TypeDescriptor<BigInteger>(BigInteger.Zero);
        public static readonly TypeDescriptor<byte> UINT8 = new TypeDescriptor<byte>(0);
        public static readonly TypeDescriptor<ushort> UINT16 = new TypeDescriptor<ushort>(0);
        public static readonly TypeDescriptor<uint> UINT32 = new TypeDescriptor<uint>(0);
        public static readonly TypeDescriptor<ulong> UINT64 = new TypeDescriptor<ulong>(0);

        public static TypeDescriptor<T> NULL<T>() where T : class => new TypeDescriptor<T>(null);
        public static TypeDescriptor<A[]> ARRAY<A>() => new TypeDescriptor<A[]>(Array.Empty<A>());

        public static bool Quantifier<T>(IEnumerable<T> vals, bool frall, Predicate<T> pred)
        {
            foreach (var u in vals)
            {
                if (pred(u) != frall) return !frall;
            }
            return frall;
        }

        public static IEnumerable<bool> AllBooleans()
        {
            yield return false;
            yield return true;
        }

        public static IEnumerable<BigInteger> IntegerRange(BigInteger? lo, BigInteger? hi)
        {
            if (lo == null)
            {
                for (var j = hi.Value; ;) { j--; yield return j; }
            }
            else if (hi == null)
            {
                for (var j = lo.Value; ; j++) { yield return j; }
            }
            else
            {
                for (var j = lo.Value; j < hi.Value; j++) { yield return j; }
            }
        }

        public static int EuclideanDivision_int(int a, int b)
        {
            if (0 <= a)
                return 0 <= b ? (int)((uint)a / (uint)b) : -(int)((uint)a / (uint)unchecked(-b));
            return 0 <= b ? -(int)((uint)-(a + 1) / (uint)b) - 1 : (int)((uint)-(a + 1) / (uint)unchecked(-b)) + 1;
        }

        public static long EuclideanDivision_long(long a, long b)
        {
            if (0 <= a)
                return 0 <= b ? (long)((ulong)a / (ulong)b) : -(long)((ulong)a / (ulong)unchecked(-b));
            return 0 <= b ? -(long)((ulong)-(a + 1) / (ulong)b) - 1 : (long)((ulong)-(a + 1) / (ulong)unchecked(-b)) + 1;
        }

        public static BigInteger EuclideanDivision(BigInteger a, BigInteger b)
        {
            if (0 <= a.Sign)
                return 0 <= b.Sign ? BigInteger.Divide(a, b) : BigInteger.Negate(BigInteger.Divide(a, BigInteger.Negate(b)));
            return 0 <= b.Sign
                ? BigInteger.Negate(BigInteger.Divide(BigInteger.Negate(a) - 1, b)) - 1
                : BigInteger.Divide(BigInteger.Negate(a) - 1, BigInteger.Negate(b)) + 1;
        }

        public static int EuclideanModulus_int(int a, int b)
        {
            uint bp = 0 <= b ? (uint)b : (uint)unchecked(-b);
            if (0 <= a) return (int)((uint)a % bp);
            uint c = (uint)unchecked(-a) % bp;
            return (int)(c == 0 ? c : bp - c);
        }

        public static long EuclideanModulus_long(long a, long b)
        {
            ulong bp = 0 <= b ? (ulong)b : (ulong)unchecked(-b);
            if (0 <= a) return (long)((ulong)a % bp);
            ulong c = (ulong)unchecked(-a) % bp;
            return (long)(c == 0 ? c : bp - c);
        }

        public static BigInteger EuclideanModulus(BigInteger a, BigInteger b)
        {
            var bp = BigInteger.Abs(b);
            if (0 <= a.Sign) return BigInteger.Remainder(a, bp);
            var c = BigInteger.Remainder(BigInteger.Negate(a), bp);
            return c.IsZero ? c : BigInteger.Subtract(bp, c);
        }

        public static Sequence<T> SeqFromArray<T>(T[] array) => new ArraySequence<T>(array);
        public static U ExpressionSequence<T, U>(T t, U u) => u;
        public static U Let<T, U>(T t, Func<T, U> f) => f(t);
        public static A Id<A>(A a) => a;

        public static byte Bv8ShiftLeft(byte a, int amount) => 8 <= amount ? (byte)0 : (byte)(a << amount);
        public static byte Bv8ShiftRight(byte a, int amount) => 8 <= amount ? (byte)0 : (byte)(a >> amount);
        public static ushort Bv16ShiftLeft(ushort a, int amount) => 16 <= amount ? (ushort)0 : (ushort)(a << amount);
        public static ushort Bv16ShiftRight(ushort a, int amount) => 16 <= amount ? (ushort)0 : (ushort)(a >> amount);
        public static uint Bv32ShiftLeft(uint a, int amount) => 32 <= amount ? 0U : a << amount;
        public static uint Bv32ShiftRight(uint a, int amount) => 32 <= amount ? 0U : a >> amount;
        public static ulong Bv64ShiftLeft(ulong a, int amount) => 64 <= amount ? 0UL : a << amount;
        public static ulong Bv64ShiftRight(ulong a, int amount) => 64 <= amount ? 0UL : a >> amount;
    }
}

namespace _System
{
    internal interface _ITuple2<out T0, out T1>
    {
        T0 dtor__0 { get; }
        T1 dtor__1 { get; }
    }

    internal sealed class Tuple2<T0, T1> : _ITuple2<T0, T1>
    {
        public T0 dtor__0 { get; }
        public T1 dtor__1 { get; }

        private Tuple2(T0 a, T1 b)
        {
            dtor__0 = a;
            dtor__1 = b;
        }

        public static _ITuple2<T0, T1> create(T0 a, T1 b) => new Tuple2<T0, T1>(a, b);

        public override bool Equals(object other)
            => other is _ITuple2<T0, T1> t
               && EqualityComparer<T0>.Default.Equals(dtor__0, t.dtor__0)
               && EqualityComparer<T1>.Default.Equals(dtor__1, t.dtor__1);

        public override int GetHashCode() => HashCode.Combine(dtor__0, dtor__1);
    }
}
