using System.Numerics;
using SharpTestBench;
using Xunit;

public sealed class AuditRegressionTests
{
    [Fact]
    public void EmptyCoverageBinsReportZeroPercentInsteadOfNaN()
    {
        var emptyPoint = new CoveragePointSnapshot("empty", 0, 0, []);
        Assert.Equal(0.0, emptyPoint.Percent);
        Assert.False(double.IsNaN(emptyPoint.Percent));

        var snapshot = new CoverageSnapshot([emptyPoint]);
        Assert.Equal(0.0, snapshot.Percent);
        Assert.False(double.IsNaN(snapshot.Percent!.Value));
    }

    [Fact]
    public void JunitTextFastPathPreservesValidStringsAndEscapesInvalidUnits()
    {
        const string plain = "Entry.CheckTransfer passed in 42 steps (alpha-beta)";
        Assert.Same(plain, JunitReport.Text(plain));

        const string validEmoji = "ok \U0001F600";
        Assert.Equal(validEmoji, JunitReport.Text(validEmoji));

        Assert.Equal("a#x00b#x7Fc#xD800d", JunitReport.Text("a\0b\u007Fc\uD800d"));
    }

    [Fact]
    public void SignedWidthBoundariesUseCachedSignBitAccurately()
    {
        Assert.Equal(-1, new SInt<W1>(-1).Value);
        Assert.Equal(0, new SInt<W1>(0).Value);
        Assert.Throws<OverflowException>(() => new SInt<W1>(1));

        Assert.Equal(-128, new SInt<W8>(-128).Value);
        Assert.Equal(127, new SInt<W8>(127).Value);
        Assert.Throws<OverflowException>(() => new SInt<W8>(128));
        Assert.Throws<OverflowException>(() => new SInt<W8>(-129));

        BigInteger min128 = -(BigInteger.One << 127);
        BigInteger max128 = (BigInteger.One << 127) - 1;
        Assert.Equal(min128, new SInt<W128>(min128).Value);
        Assert.Equal(max128, new SInt<W128>(max128).Value);
        Assert.Throws<OverflowException>(() => new SInt<W128>(max128 + 1));
    }

    [Fact]
    public void VectorTextRoundTripsWideFourStateVectors()
    {
        string pattern = string.Concat(Enumerable.Repeat("01XZ", 64));
        var parsed = LogicVector<W256>.Parse(pattern);
        Assert.Equal(pattern, parsed.ToString());
    }
}
