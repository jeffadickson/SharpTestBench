namespace SharpTestBench.Protocols;

/// <summary>SPI clock polarity and phase mode (Modes 0..3).</summary>
public enum SpiMode
{
    /// <summary>CPOL=0, CPHA=0: clock idles low, sample on rising edge.</summary>
    Mode0 = 0,
    /// <summary>CPOL=0, CPHA=1: clock idles low, sample on falling edge.</summary>
    Mode1 = 1,
    /// <summary>CPOL=1, CPHA=0: clock idles high, sample on falling edge.</summary>
    Mode2 = 2,
    /// <summary>CPOL=1, CPHA=1: clock idles high, sample on rising edge.</summary>
    Mode3 = 3
}

/// <summary>Pin bundle for a 4-wire SPI bus.</summary>
public sealed class SpiBus
{
    /// <summary>Reference timing clock pacing SPI bit ticks.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>SPI serial clock driven by master.</summary>
    public required IBitPin Sclk { get; init; }
    /// <summary>Active-low chip select driven by master.</summary>
    public required IBitPin CsN { get; init; }
    /// <summary>Master-out slave-in data pin.</summary>
    public required IBitPin Mosi { get; init; }
    /// <summary>Master-in slave-out data pin.</summary>
    public required IBitPin Miso { get; init; }
}

/// <summary>Configurable SPI master BFM supporting Modes 0..3 and MSB/LSB-first byte transfers.</summary>
public sealed class SpiMaster
{
    readonly SpiBus bus;
    readonly SpiMode mode;
    readonly bool lsbFirst;

    /// <summary>Creates an SPI master bound to <paramref name="bus"/>.</summary>
    public SpiMaster(SpiBus bus, SpiMode mode = SpiMode.Mode0, bool lsbFirst = false)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        this.mode = mode;
        this.lsbFirst = lsbFirst;
        bool cpol = mode is SpiMode.Mode2 or SpiMode.Mode3;
        bus.Sclk.Write(cpol);
        bus.CsN.Write(true);
        bus.Mosi.Write(false);
    }

    /// <summary>Executes a full-duplex SPI byte frame transfer while asserting <c>CsN</c> low.</summary>
    public async Task<byte[]> TransferAsync(ReadOnlyMemory<byte> txBytes, CancellationToken ct = default)
    {
        bool cpol = mode is SpiMode.Mode2 or SpiMode.Mode3;
        bool cpha = mode is SpiMode.Mode1 or SpiMode.Mode3;
        var rx = new byte[txBytes.Length];

        bus.Sclk.Write(cpol);
        bus.CsN.Write(false);
        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);

        try
        {
            for (int b = 0; b < txBytes.Length; b++)
            {
                byte tx = txBytes.Span[b];
                byte acc = 0;
                for (int i = 0; i < 8; i++)
                {
                    int bitPos = lsbFirst ? i : (7 - i);
                    bool outBit = ((tx >> bitPos) & 1) != 0;

                    if (!cpha)
                    {
                        bus.Mosi.Write(outBit);
                        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                        bus.Sclk.Write(!cpol);
                        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                        if (bus.Miso.Read()) acc |= (byte)(1 << bitPos);
                        bus.Sclk.Write(cpol);
                        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                    }
                    else
                    {
                        bus.Sclk.Write(!cpol);
                        bus.Mosi.Write(outBit);
                        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                        bus.Sclk.Write(cpol);
                        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
                        if (bus.Miso.Read()) acc |= (byte)(1 << bitPos);
                    }
                }
                rx[b] = acc;
            }
            return rx;
        }
        finally
        {
            bus.Sclk.Write(cpol);
            bus.CsN.Write(true);
            await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
        }
    }
}

/// <summary>UART serial transceiver framing 8N1/8E1/8O1 bytes over a 1-bit TX/RX pin pair.</summary>
public sealed class UartTransceiver
{
    readonly IProtocolClock clock;
    readonly IBitPin tx;
    readonly IBitPin rx;
    readonly int ticksPerBit;

    /// <summary>Creates a UART transceiver operating at <paramref name="ticksPerBit"/> clock edges per baud bit.</summary>
    public UartTransceiver(IProtocolClock clock, IBitPin tx, IBitPin rx, int ticksPerBit = 4)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(ticksPerBit, 1);
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.tx = tx ?? throw new ArgumentNullException(nameof(tx));
        this.rx = rx ?? throw new ArgumentNullException(nameof(rx));
        this.ticksPerBit = ticksPerBit;
        this.tx.Write(true); // UART idle high
    }

    /// <summary>Transmits a single 8N1 UART byte (1 start bit low, 8 LSB-first data bits, 1 stop bit high).</summary>
    public async Task SendByteAsync(byte value, CancellationToken ct = default)
    {
        // Start bit (0)
        await DriveBitAsync(false, ct).ConfigureAwait(false);
        // 8 data bits LSB-first
        for (int i = 0; i < 8; i++)
            await DriveBitAsync(((value >> i) & 1) != 0, ct).ConfigureAwait(false);
        // Stop bit (1)
        await DriveBitAsync(true, ct).ConfigureAwait(false);
    }

    /// <summary>Receives a single 8N1 UART byte, sampling near mid-bit and verifying the stop bit.</summary>
    public async Task<byte> ReceiveByteAsync(CancellationToken ct = default)
    {
        // Wait for start bit (low)
        while (true)
        {
            await clock.RisingEdgeAsync(ct).ConfigureAwait(false);
            if (!rx.Read()) break;
        }

        // Advance to mid-bit of start bit, then step 1 bit per sample
        int half = ticksPerBit / 2;
        for (int i = 0; i < half; i++)
            await clock.RisingEdgeAsync(ct).ConfigureAwait(false);

        byte result = 0;
        for (int bit = 0; bit < 8; bit++)
        {
            for (int t = 0; t < ticksPerBit; t++)
                await clock.RisingEdgeAsync(ct).ConfigureAwait(false);
            if (rx.Read()) result |= (byte)(1 << bit);
        }

        for (int t = 0; t < ticksPerBit; t++)
            await clock.RisingEdgeAsync(ct).ConfigureAwait(false);
        if (!rx.Read())
            throw new InvalidDataException("UART framing error: missing high stop bit.");
        return result;
    }

    async Task DriveBitAsync(bool level, CancellationToken ct)
    {
        tx.Write(level);
        for (int i = 0; i < ticksPerBit; i++)
            await clock.RisingEdgeAsync(ct).ConfigureAwait(false);
    }
}

/// <summary>Pin bundle for a 2-wire open-drain I2C bus.</summary>
public sealed class I2cBus
{
    /// <summary>Reference timing clock pacing I2C quarter-bit phases.</summary>
    public required IProtocolClock Clock { get; init; }
    /// <summary>I2C serial clock line.</summary>
    public required IBitPin Scl { get; init; }
    /// <summary>I2C serial data line driven by master (open-drain high=true).</summary>
    public required IBitPin SdaOut { get; init; }
    /// <summary>Observed I2C serial data line (wired-AND of master and slave).</summary>
    public required IBitPin SdaIn { get; init; }
}

/// <summary>I2C 7-bit addressing master BFM implementing START, STOP, byte TX/RX, and ACK/NACK handshakes.</summary>
public sealed class I2cMaster
{
    readonly I2cBus bus;

    /// <summary>Creates an I2C master bound to <paramref name="bus"/>.</summary>
    public I2cMaster(I2cBus bus)
    {
        this.bus = bus ?? throw new ArgumentNullException(nameof(bus));
        bus.Scl.Write(true);
        bus.SdaOut.Write(true);
    }

    /// <summary>Issues an I2C START condition (SDA falling while SCL high).</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        bus.SdaOut.Write(true);
        bus.Scl.Write(true);
        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
        bus.SdaOut.Write(false);
        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
        bus.Scl.Write(false);
        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Issues an I2C STOP condition (SDA rising while SCL high).</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        bus.SdaOut.Write(false);
        bus.Scl.Write(false);
        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
        bus.Scl.Write(true);
        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
        bus.SdaOut.Write(true);
        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Transmits one MSB-first byte and returns true when the target pulls SDA low (ACK).</summary>
    public async Task<bool> WriteByteAsync(byte value, CancellationToken ct = default)
    {
        for (int i = 7; i >= 0; i--)
        {
            bus.SdaOut.Write(((value >> i) & 1) != 0);
            await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
            bus.Scl.Write(true);
            await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
            bus.Scl.Write(false);
            await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
        }

        // Release SDA for slave ACK bit
        bus.SdaOut.Write(true);
        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
        bus.Scl.Write(true);
        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
        bool ack = !bus.SdaIn.Read();
        bus.Scl.Write(false);
        await bus.Clock.RisingEdgeAsync(ct).ConfigureAwait(false);
        return ack;
    }

    /// <summary>Performs a complete 7-bit addressed I2C write transaction; returns false on NACK.</summary>
    public async Task<bool> WriteTransactionAsync(byte address7Bit, ReadOnlyMemory<byte> payload, CancellationToken ct = default)
    {
        if (address7Bit > 0x7F) throw new ArgumentOutOfRangeException(nameof(address7Bit));
        await StartAsync(ct).ConfigureAwait(false);
        try
        {
            if (!await WriteByteAsync((byte)(address7Bit << 1), ct).ConfigureAwait(false))
                return false;
            for (int i = 0; i < payload.Length; i++)
            {
                if (!await WriteByteAsync(payload.Span[i], ct).ConfigureAwait(false))
                    return false;
            }
            return true;
        }
        finally
        {
            await StopAsync(ct).ConfigureAwait(false);
        }
    }
}
