namespace SharpTestBench.Protocols;

/// <summary>Standard AMBA AXI 2-bit response encoding.</summary>
public enum AxiResponse : byte
{
    /// <summary>Normal access success (0b00).</summary>
    Okay = 0,
    /// <summary>Exclusive access okay (0b01).</summary>
    ExOkay = 1,
    /// <summary>Slave error (0b10).</summary>
    SlvErr = 2,
    /// <summary>Decode error (0b11).</summary>
    DecErr = 3
}

/// <summary>2-bit AXI response width (<c>BRESP</c> / <c>RRESP</c>).</summary>
public readonly struct AxiRespWidth : IWidth
{
    /// <inheritdoc />
    public static int Bits => 2;
}

/// <summary>Result of a single AXI4-Lite read transaction.</summary>
/// <typeparam name="TData">Compile-time read data width.</typeparam>
/// <param name="Data">Read payload.</param>
/// <param name="Response">AXI read response code.</param>
public readonly record struct AxiLiteReadResult<TData>(UInt<TData> Data, AxiResponse Response) where TData : struct, IWidth;

/// <summary>Pin bundle for an AMBA AXI4-Lite master interface.</summary>
/// <typeparam name="TAddr">Address width.</typeparam>
/// <typeparam name="TData">Data width.</typeparam>
/// <typeparam name="TStrb">Write-strobe width (typically <c>TData / 8</c>).</typeparam>
public sealed record AxiLitePins<TAddr, TData, TStrb>(
    IProtocolClock Clock,
    IBitPin AwValid, IBitPin AwReady, IVectorPin<TAddr> AwAddr,
    IBitPin WValid, IBitPin WReady, IVectorPin<TData> WData, IVectorPin<TStrb> WStrb,
    IBitPin BValid, IBitPin BReady, IVectorPin<AxiRespWidth> BResp,
    IBitPin ArValid, IBitPin ArReady, IVectorPin<TAddr> ArAddr,
    IBitPin RValid, IBitPin RReady, IVectorPin<TData> RData, IVectorPin<AxiRespWidth> RResp)
    where TAddr : struct, IWidth
    where TData : struct, IWidth
    where TStrb : struct, IWidth;

/// <summary>Typed AMBA AXI4-Lite master BFM with concurrent AW/W channel handshaking and response checking.</summary>
public sealed class AxiLiteMaster<TAddr, TData, TStrb>
    where TAddr : struct, IWidth
    where TData : struct, IWidth
    where TStrb : struct, IWidth
{
    readonly AxiLitePins<TAddr, TData, TStrb> pins;

    /// <summary>Create an AXI4-Lite master BFM bound to <paramref name="pins"/>.</summary>
    public AxiLiteMaster(AxiLitePins<TAddr, TData, TStrb> pins)
    {
        ArgumentNullException.ThrowIfNull(pins);
        this.pins = pins;
    }

    /// <summary>Execute an AXI4-Lite write transaction (presenting AW and W concurrently, then awaiting B).</summary>
    public async Task<AxiResponse> WriteAsync(UInt<TAddr> address, UInt<TData> data, UInt<TStrb>? strobe = null, CancellationToken cancellation = default)
    {
        UInt<TStrb> strb = strobe ?? new UInt<TStrb>((System.Numerics.BigInteger.One << TStrb.Bits) - 1);
        pins.AwAddr.Write(address);
        pins.WData.Write(data);
        pins.WStrb.Write(strb);
        pins.AwValid.Write(true);
        pins.WValid.Write(true);

        bool awDone = false, wDone = false;
        while (!awDone || !wDone)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (!awDone && pins.AwReady.Read()) { awDone = true; pins.AwValid.Write(false); }
            if (!wDone && pins.WReady.Read()) { wDone = true; pins.WValid.Write(false); }
        }

        pins.BReady.Write(true);
        AxiResponse resp;
        while (true)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (pins.BValid.Read())
            {
                resp = (AxiResponse)(byte)pins.BResp.Read().Value;
                break;
            }
        }
        pins.BReady.Write(false);
        return resp;
    }

    /// <summary>Execute an AXI4-Lite read transaction (AR handshake followed by R channel response).</summary>
    public async Task<AxiLiteReadResult<TData>> ReadAsync(UInt<TAddr> address, CancellationToken cancellation = default)
    {
        pins.ArAddr.Write(address);
        pins.ArValid.Write(true);
        while (true)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (pins.ArReady.Read()) break;
        }
        pins.ArValid.Write(false);

        pins.RReady.Write(true);
        UInt<TData> data;
        AxiResponse resp;
        while (true)
        {
            await pins.Clock.RisingEdgeAsync(cancellation);
            if (pins.RValid.Read())
            {
                data = pins.RData.Read();
                resp = (AxiResponse)(byte)pins.RResp.Read().Value;
                break;
            }
        }
        pins.RReady.Write(false);
        return new(data, resp);
    }
}
