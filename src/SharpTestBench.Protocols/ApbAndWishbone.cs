namespace SharpTestBench.Protocols;

/// <summary>Pin bundle for an AMBA APB3/APB4 master interface.</summary>
public sealed record ApbPins<WAddr, WData>(
    IProtocolClock Clock,
    IBitPin PSel, IBitPin PEnable, IBitPin PWrite,
    IVectorPin<WAddr> PAddr, IVectorPin<WData> PWData, IVectorPin<WData> PRData,
    IBitPin PReady, IBitPin? PSlvErr = null)
    where WAddr : struct, IWidth
    where WData : struct, IWidth;

/// <summary>Typed AMBA APB3/APB4 master BFM implementing SETUP and ACCESS phases with <c>PREADY</c> wait states.</summary>
public sealed class ApbMaster<WAddr, WData>
    where WAddr : struct, IWidth
    where WData : struct, IWidth
{
    readonly ApbPins<WAddr, WData> pins;

    /// <summary>Create an APB master bound to <paramref name="pins"/>.</summary>
    public ApbMaster(ApbPins<WAddr, WData> pins)
    {
        ArgumentNullException.ThrowIfNull(pins);
        this.pins = pins;
    }

    /// <summary>Execute a single APB write transfer; returns true when <c>PSLVERR</c> was asserted.</summary>
    public async Task<bool> WriteAsync(UInt<WAddr> address, UInt<WData> data, CancellationToken cancellation = default)
    {
        pins.PAddr.Write(address);
        pins.PWData.Write(data);
        pins.PWrite.Write(true);
        pins.PSel.Write(true);
        pins.PEnable.Write(false);
        await pins.Clock.RisingEdgeAsync(cancellation);

        pins.PEnable.Write(true);
        bool err;
        while (true)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (pins.PReady.Read())
            {
                err = pins.PSlvErr?.Read() ?? false;
                break;
            }
        }
        pins.PSel.Write(false);
        pins.PEnable.Write(false);
        return err;
    }

    /// <summary>Execute a single APB read transfer; returns the read value and <c>PSLVERR</c> flag.</summary>
    public async Task<(UInt<WData> Data, bool SlaveError)> ReadAsync(UInt<WAddr> address, CancellationToken cancellation = default)
    {
        pins.PAddr.Write(address);
        pins.PWrite.Write(false);
        pins.PSel.Write(true);
        pins.PEnable.Write(false);
        await pins.Clock.RisingEdgeAsync(cancellation);

        pins.PEnable.Write(true);
        UInt<WData> data;
        bool err;
        while (true)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (pins.PReady.Read())
            {
                data = pins.PRData.Read();
                err = pins.PSlvErr?.Read() ?? false;
                break;
            }
        }
        pins.PSel.Write(false);
        pins.PEnable.Write(false);
        return (data, err);
    }
}

/// <summary>Pin bundle for a Wishbone B4 classic master interface.</summary>
public sealed record WishbonePins<WAddr, WData>(
    IProtocolClock Clock,
    IBitPin Cyc, IBitPin Stb, IBitPin We,
    IVectorPin<WAddr> Adr, IVectorPin<WData> DatOut, IVectorPin<WData> DatIn,
    IBitPin Ack, IBitPin? Err = null)
    where WAddr : struct, IWidth
    where WData : struct, IWidth;

/// <summary>Typed Wishbone B4 classic master BFM handling <c>ACK</c>/<c>ERR</c> termination.</summary>
public sealed class WishboneMaster<WAddr, WData>
    where WAddr : struct, IWidth
    where WData : struct, IWidth
{
    readonly WishbonePins<WAddr, WData> pins;

    /// <summary>Create a Wishbone master bound to <paramref name="pins"/>.</summary>
    public WishboneMaster(WishbonePins<WAddr, WData> pins)
    {
        ArgumentNullException.ThrowIfNull(pins);
        this.pins = pins;
    }

    /// <summary>Perform a single Wishbone write cycle; returns true if <c>ERR</c> terminated the transfer.</summary>
    public async Task<bool> WriteAsync(UInt<WAddr> address, UInt<WData> data, CancellationToken cancellation = default)
    {
        pins.Adr.Write(address);
        pins.DatOut.Write(data);
        pins.We.Write(true);
        pins.Cyc.Write(true);
        pins.Stb.Write(true);
        bool err = false;
        while (true)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (pins.Err?.Read() == true) { err = true; break; }
            if (pins.Ack.Read()) break;
        }
        pins.Stb.Write(false);
        pins.Cyc.Write(false);
        pins.We.Write(false);
        return err;
    }

    /// <summary>Perform a single Wishbone read cycle; returns read data and <c>ERR</c> flag.</summary>
    public async Task<(UInt<WData> Data, bool Error)> ReadAsync(UInt<WAddr> address, CancellationToken cancellation = default)
    {
        pins.Adr.Write(address);
        pins.We.Write(false);
        pins.Cyc.Write(true);
        pins.Stb.Write(true);
        UInt<WData> data = new(0);
        bool err = false;
        while (true)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (pins.Err?.Read() == true) { err = true; break; }
            if (pins.Ack.Read()) { data = pins.DatIn.Read(); break; }
        }
        pins.Stb.Write(false);
        pins.Cyc.Write(false);
        return (data, err);
    }
}

/// <summary>Generic ordered or keyed transaction scoreboard with mismatch diagnostics and drain verification.</summary>
/// <typeparam name="T">Transaction type.</typeparam>
public sealed class ProtocolScoreboard<T>
{
    readonly Queue<T> expected = new();
    readonly IEqualityComparer<T> comparer;

    /// <summary>Total transactions verified as matching.</summary>
    public int Matched { get; private set; }
    /// <summary>Count of expected transactions still awaiting observation.</summary>
    public int Pending => expected.Count;

    /// <summary>Create an ordered transaction scoreboard.</summary>
    public ProtocolScoreboard(IEqualityComparer<T>? comparer = null) =>
        this.comparer = comparer ?? EqualityComparer<T>.Default;

    /// <summary>Enqueue an expected transaction predicted by the reference model.</summary>
    public void Expect(T item) => expected.Enqueue(item);

    /// <summary>Verify an observed DUT transaction against the next expected item.</summary>
    public void Observe(T actual)
    {
        if (expected.Count == 0)
            throw new InvalidOperationException($"Unexpected transaction observed after {Matched} matches: {actual}");
        var want = expected.Dequeue();
        if (!comparer.Equals(want, actual))
            throw new InvalidOperationException($"Scoreboard mismatch at transaction #{Matched}: expected {want}, observed {actual}");
        Matched++;
    }

    /// <summary>Assert that all expected transactions were observed with none remaining pending.</summary>
    public void AssertDrained()
    {
        if (expected.Count > 0)
            throw new InvalidOperationException($"Scoreboard has {expected.Count} unobserved expected transaction(s) (next: {expected.Peek()}).");
    }
}
