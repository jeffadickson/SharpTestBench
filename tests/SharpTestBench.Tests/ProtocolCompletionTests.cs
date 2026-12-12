using SharpTestBench.Protocols;
using SharpTestBench.Protocols.Pcie;
using Xunit;

namespace SharpTestBench.Tests;

/// <summary>Exercise non-posted transactions with a real link and controlled peer failures.</summary>
public sealed class ProtocolCompletionTests
{
    readonly PcieRootComplex root = new();
    readonly PcieDevice device = new();
    readonly BarConfig io;
    readonly BarConfig mem;
    readonly PciePort port;
    PcieFunction Function => device.Functions[0];
    static CancellationToken Token => Xunit.TestContext.Current.CancellationToken;

    public ProtocolCompletionTests()
    {
        io = Function.RegisterBar(0, 256, BarType.Io);
        mem = Function.RegisterBar(1, 8192);
        port = root.Connect(device.UpstreamPort);
    }

    [Fact]
    public async Task RejectedIoDoesNotConsumeTagsOrReportSuccess()
    {
        await root.EnumerateAsync(Token);
        Function.Config.Command &= ~PcieCommandFlags.IoSpace;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        async Task Rejected(Task operation)
        {
            Assert.True(operation.IsCompleted);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => operation);
            Assert.Contains("UnsupportedRequest", error.Message);
        }
        for (int i = 0; i < 257; i++)
            await Rejected(root.IoWriteAsync(io.BaseAddress, new byte[] { 42 }, limit.Token));
        await Rejected(root.IoReadAsync(io.BaseAddress, 1, limit.Token));
        await Rejected(Function.IoReadAsync(128, 1, limit.Token));
        await Rejected(Function.IoWriteAsync(128, new byte[] { 42 }, limit.Token));
        Function.Config.Command |= PcieCommandFlags.IoSpace;
        Assert.Equal(new byte[4], await root.IoReadAsync(io.BaseAddress, 4, limit.Token));
        Assert.Equal(new byte[4], await root.MemReadAsync(mem.BaseAddress, 4, limit.Token));
    }

    [Fact]
    public async Task IoTransfersUseOnlySingleWordPackets()
    {
        await root.EnumerateAsync(Token);
        var receive = device.UpstreamPort.ReceiveHandler!;
        var packets = new List<Tlp>();
        device.UpstreamPort.ReceiveHandler = t => { packets.Add(t); return receive(t); };
        var rng = new Random(20261212);
        for (int offset = 0; offset < 4; offset++)
        for (int length = 1; length <= 4; length++)
        {
            packets.Clear();
            byte[] bytes = new byte[length];
            rng.NextBytes(bytes);
            ulong address = io.BaseAddress + (uint)offset;
            await root.IoWriteAsync(address, bytes, Token);
            Assert.All(packets, t => Assert.Equal(1, t.LengthDwords));
            Assert.Equal(bytes, await root.IoReadAsync(address, length, Token));
            Assert.Equal(offset + length > 4 ? 4 : 2, packets.Count);
            Assert.All(packets, t => Assert.Equal(1, t.LengthDwords));
        }
        packets.Clear();
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            root.IoWriteAsync(io.BaseAddress + 255, new byte[] { 7, 8 }, Token));
        Assert.Empty(packets);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectMalformedReadAndCancelDuringSend(bool host)
    {
        await root.EnumerateAsync(Token);
        var peer = host ? device.UpstreamPort : port;
        Task<byte[]> Read(CancellationToken ct) => host
            ? root.MemReadAsync(mem.BaseAddress, 8, ct)
            : Function.MemReadAsync(128, 8, ct);
        foreach (bool empty in new[] { true, false })
        {
            peer.ReceiveHandler = t => peer.SendTlpAsync(new Tlp {
                FmtType = empty ? TlpType.Cpl : TlpType.CplD, Tag = t.Tag,
                RequesterId = t.RequesterId, LengthDwords = empty ? 0 : 1,
                ByteCount = empty ? 0 : 4, Data = empty ? [] : [42] });
            var read = Read(Token);
            Assert.True(read.IsCompleted);
            await Assert.ThrowsAsync<InvalidOperationException>(() => read);
        }

        // Gate the send itself. Cancellation must settle before the peer replies.
        var gate = new TaskCompletionSource();
        Task? delivery = null;
        async Task Deliver(Tlp t)
        {
            await gate.Task;
            await peer.SendTlpAsync(new Tlp { FmtType = TlpType.CplD, Tag = t.Tag,
                RequesterId = t.RequesterId, LengthDwords = 2, ByteCount = 8, Data = [42, 0] });
        }
        peer.ReceiveHandler = t => delivery = Deliver(t);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var pending = Read(stop.Token);
        stop.Cancel();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                pending.WaitAsync(TimeSpan.FromSeconds(2), Token));
        }
        finally { gate.SetResult(); }
        await delivery!;
        Assert.True(pending.IsCanceled);
        Assert.Equal(42, BitConverter.ToInt32(await Read(Token)));
    }
}
