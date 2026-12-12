using SharpTestBench.Protocols.Pcie;
using Xunit;

namespace SharpTestBench.Tests;

/// <summary>Check tag ownership on both sides of the link handoff.</summary>
public sealed class ProtocolTagRecoveryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedOrCanceledDispatchLeavesAllTagsReusable(bool host)
    {
        var root = new PcieRootComplex();
        var ep = new PcieDevice();
        var fn = ep.Functions[0];
        var bar = fn.RegisterBar(0, 4096);
        var port = root.Connect(ep.UpstreamPort);
        var ct = Xunit.TestContext.Current.CancellationToken;
        await root.EnumerateAsync(ct);
        var sender = host ? port : ep.UpstreamPort;
        var peer = host ? ep.UpstreamPort : port;
        Task<byte[]> Read(CancellationToken token) => host
            ? root.MemReadAsync(bar.BaseAddress, 4, token)
            : fn.MemReadAsync(0, 4, token);

        // Exceptional sends must survive more than one complete tag rotation.
        peer.ReceiveHandler = _ => throw new IOException("send rejected");
        for (int i = 0; i < 257; i++)
            await Assert.ThrowsAsync<IOException>(() => Read(ct));
        peer.ReceiveHandler = _ => Task.FromCanceled(new CancellationToken(true));
        for (int i = 0; i < 257; i++)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Read(ct));

        var received = new List<Tlp>();
        peer.ReceiveHandler = t => { received.Add(t); return Task.CompletedTask; };
        // Hold a request before acceptance. Even a gate that ignores cancellation
        // cannot retain a tag or dispatch the request when it eventually opens.
        var ready = new TaskCompletionSource();
        int attempts = 0;
        sender.WaitForRequestReadyAsync = _ => { attempts++; return ready.Task; };
        sender.Credits.NonPostedHeader = 64;
        for (int i = 0; i < 257; i++)
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var blocked = Read(cancel.Token);
            Assert.False(blocked.IsCompleted);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                blocked.WaitAsync(TimeSpan.FromSeconds(2), ct));
        }
        Assert.Equal(257, attempts);
        Assert.Empty(received);
        Assert.Equal(64, sender.Credits.NonPostedHeader);
        ready.SetResult();
        Assert.Empty(received);
        sender.WaitForRequestReadyAsync = _ => throw new IOException("not ready");
        await Assert.ThrowsAsync<IOException>(() => Read(ct));
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Read(canceled.Token));
        }
        Assert.Equal(64, sender.Credits.NonPostedHeader);
        var open = new TaskCompletionSource();
        sender.WaitForRequestReadyAsync = _ => open.Task;
        var delayed = Read(ct);
        Assert.Empty(received);
        open.SetResult();
        Assert.Single(received);
        await Reply(0);
        Assert.Equal(0, BitConverter.ToInt32(await delayed));
        received.Clear();
        sender.WaitForRequestReadyAsync = null;

        // A successful handoff with no reply is different. Only the caller exits.
        using var waiter = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var abandoned = Read(waiter.Token);
        waiter.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        var reads = Enumerable.Range(0, 255).Select(_ => Read(ct)).ToArray();
        Assert.Equal(256, received.Count);
        Assert.Equal(256, received.Select(t => t.Tag).Distinct().Count());
        await Assert.ThrowsAsync<InvalidOperationException>(() => Read(ct));

        Task Reply(int i) => peer.SendTlpAsync(new Tlp { FmtType = TlpType.CplD,
            RequesterId = received[i].RequesterId, Tag = received[i].Tag,
            ByteCount = 4, LengthDwords = 1, Data = [(uint)i] });
        await Reply(0);
        Assert.All(reads, read => Assert.False(read.IsCompleted));
        var replacement = Read(ct);
        Assert.Equal(received[0].Tag, received[256].Tag);
        await Reply(256);
        Assert.Equal(256, BitConverter.ToInt32(await replacement));
        for (int i = 1; i <= 255; i++)
        {
            await Reply(i);
            Assert.Equal(i, BitConverter.ToInt32(await reads[i - 1]));
        }
    }

    [Fact]
    public async Task ReadinessCoversIoAndConfigurationButNeverBlocksPostedTraffic()
    {
        var root = new PcieRootComplex();
        var ep = new PcieDevice();
        var fn = ep.Functions[0];
        var io = fn.RegisterBar(0, 256, BarType.Io);
        var mem = fn.RegisterBar(1, 4096);
        var port = root.Connect(ep.UpstreamPort);
        var ct = Xunit.TestContext.Current.CancellationToken;
        await root.EnumerateAsync(ct);
        int hostCalls = 0, deviceCalls = 0;
        port.WaitForRequestReadyAsync = _ => { hostCalls++; return Task.CompletedTask; };
        ep.UpstreamPort.WaitForRequestReadyAsync = _ => { deviceCalls++; return Task.CompletedTask; };
        await root.MemWriteAsync(mem.BaseAddress, new byte[] { 1 }, ct);
        await fn.MemWriteAsync(0, new byte[] { 2 }, ct);
        Assert.Equal(0, hostCalls);
        Assert.Equal(0, deviceCalls);
        uint command = await root.ConfigRead32Async(fn.Id, 1, ct);
        await root.ConfigWrite32Async(fn.Id, 1, command, ct);
        await root.IoWriteAsync(io.BaseAddress, new byte[] { 42 }, ct);
        Assert.Equal(new byte[] { 42 }, await root.IoReadAsync(io.BaseAddress, 1, ct));
        Assert.Equal(4, hostCalls);
        Assert.Equal(0, deviceCalls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fn.IoWriteAsync(128, new byte[] { 1 }, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fn.IoReadAsync(128, 1, ct));
        Assert.Equal(2, deviceCalls);
        Assert.Equal(4, hostCalls);
    }

}
