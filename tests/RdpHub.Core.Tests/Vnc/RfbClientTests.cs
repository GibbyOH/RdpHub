using System.Drawing;
using System.IO.Compression;
using RdpHub.Core.Vnc;

namespace RdpHub.Core.Tests.Vnc;

public sealed class RfbHandshakeTests
{
    [Theory]
    [InlineData("RFB 003.889\n", 8)]
    [InlineData("RFB 003.008\n", 8)]
    [InlineData("RFB 003.007\n", 7)]
    [InlineData("RFB 003.003\n", 3)]
    [InlineData("RFB 003.005\n", 3)]
    public void Negotiate_RepliesWithVersionSpoken(string banner, int minor)
    {
        Assert.Equal((3, minor), RfbHandshake.Negotiate(banner));
    }

    [Theory]
    [InlineData("SSH-2.0-Open")]
    [InlineData("RFB 004.001\n")]
    public void Negotiate_NotVnc_Throws(string banner)
    {
        Assert.Throws<VncProtocolException>(() => RfbHandshake.Negotiate(banner));
    }

    [Fact]
    public void ChooseSecurity_MacWithUserName_UsesAppleSignIn()
    {
        Assert.Equal(30, RfbHandshake.ChooseSecurity(new byte[] { 30, 33, 36, 35, 2 }, new VncCredentials("josh", "pw")));
    }

    [Fact]
    public void ChooseSecurity_PasswordOnly_UsesVncPassword()
    {
        Assert.Equal(2, RfbHandshake.ChooseSecurity(new byte[] { 30, 2 }, new VncCredentials(null, "pw")));
    }

    [Fact]
    public void ChooseSecurity_NoSecurityOffered_UsesNone()
    {
        Assert.Equal(1, RfbHandshake.ChooseSecurity(new byte[] { 2, 1 }, new VncCredentials("josh", "pw")));
    }

    [Fact]
    public void ChooseSecurity_MacWithoutUserName_AsksForIt()
    {
        var error = Assert.Throws<VncAuthenticationException>(() => RfbHandshake.ChooseSecurity(new byte[] { 30, 33 }, new VncCredentials("", "pw")));
        Assert.Contains("user name", error.Message);
    }

    [Fact]
    public void ChooseSecurity_NothingSupported_Throws()
    {
        Assert.Throws<VncProtocolException>(() => RfbHandshake.ChooseSecurity(new byte[] { 19, 33 }, new VncCredentials("josh", "pw")));
    }
}

public sealed class RfbClientTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Connect_SignsInToMacAndReplies38()
    {
        await using var server = new FakeVncServer();
        var accepting = server.AcceptAsync(64, 48);

        using var client = await RfbClient.ConnectAsync("127.0.0.1", server.Port, new VncCredentials("josh", "hunter2"), Timeout, CancellationToken.None);

        Assert.True(await accepting);
        Assert.Equal("RFB 003.008\n", server.ClientVersion);
        Assert.Equal(30, server.ChosenSecurity);
        Assert.Equal("Josh's Mac mini", client.Init.Name);
        Assert.Equal((64, 48), (client.Framebuffer.Width, client.Framebuffer.Height));
    }

    [Fact]
    public async Task Connect_WrongPassword_ThrowsWithReason()
    {
        await using var server = new FakeVncServer();
        var accepting = server.AcceptAsync(64, 48);

        var error = await Assert.ThrowsAsync<VncAuthenticationException>(() =>
            RfbClient.ConnectAsync("127.0.0.1", server.Port, new VncCredentials("josh", "wrong"), Timeout, CancellationToken.None));

        Assert.False(await accepting);
        Assert.Contains("Authentication failed", error.Message);
    }

    [Fact]
    public async Task Connect_VncPasswordServer_SignsInWithPasswordOnly()
    {
        await using var server = new FakeVncServer { Version = "RFB 003.008\n", Offered = new byte[] { 2 } };
        var accepting = server.AcceptAsync(8, 8);

        using var client = await RfbClient.ConnectAsync("127.0.0.1", server.Port, new VncCredentials(null, "hunter2"), Timeout, CancellationToken.None);

        Assert.True(await accepting);
        Assert.Equal(2, server.ChosenSecurity);
    }

    [Fact]
    public async Task Run_AppliesRawCopyRectAndZrleUpdates()
    {
        await using var server = new FakeVncServer();
        var accepting = server.AcceptAsync(4, 2);
        using var client = await RfbClient.ConnectAsync("127.0.0.1", server.Port, new VncCredentials("josh", "hunter2"), Timeout, CancellationToken.None);
        await accepting;
        var updated = new TaskCompletionSource<Rectangle>();
        client.Updated += rect => updated.TrySetResult(rect);

        var running = client.RunAsync(CancellationToken.None);

        // SetPixelFormat (20), SetEncodings (4 + 4n), then a full update request (10).
        var setPixelFormat = await server.ReadAsync(20);
        Assert.Equal(0, setPixelFormat[0]);
        Assert.Equal(32, setPixelFormat[4]);
        var encodingsHeader = await server.ReadAsync(4);
        Assert.Equal(2, encodingsHeader[0]);
        await server.ReadAsync(encodingsHeader[3] * 4);
        var request = await server.ReadAsync(10);
        Assert.Equal(new byte[] { 3, 0, 0, 0, 0, 0, 0, 4, 0, 2 }, request);

        var raw = new byte[] { 0x03, 0x02, 0x01, 0, 0x06, 0x05, 0x04, 0 }; // two pixels: 0x010203, 0x040506
        var zrle = Compress(new byte[] { 1, 0xFF, 0, 0 });                  // solid tile, colour 0x0000FF
        var update = new byte[] { 0, 0 }.Concat(FakeVncServer.U16(3))
            .Concat(FakeVncServer.Rect(0, 0, 2, 1, RfbEncoding.Raw)).Concat(raw)
            .Concat(FakeVncServer.Rect(0, 1, 2, 1, RfbEncoding.CopyRect)).Concat(FakeVncServer.U16(0)).Concat(FakeVncServer.U16(0))
            .Concat(FakeVncServer.Rect(2, 0, 2, 2, RfbEncoding.Zrle)).Concat(FakeVncServer.U32(zrle.Length)).Concat(zrle)
            .ToArray();
        await server.Stream.WriteAsync(update);

        Assert.Equal(new Rectangle(0, 0, 4, 2), await updated.Task.WaitAsync(Timeout));
        Assert.Equal(new[] { 0x010203, 0x040506, 0xFF, 0xFF, 0x010203, 0x040506, 0xFF, 0xFF }, client.Framebuffer.Pixels);
        var next = await server.ReadAsync(10);
        Assert.Equal(1, next[1]); // Incremental from now on.

        server.Stream.Close();
        await running.WaitAsync(Timeout); // The server hanging up ends the loop without an error.
    }

    [Fact]
    public async Task Run_DesktopSizeResizesAndAsksForEverything()
    {
        await using var server = new FakeVncServer();
        var accepting = server.AcceptAsync(4, 2);
        using var client = await RfbClient.ConnectAsync("127.0.0.1", server.Port, new VncCredentials("josh", "hunter2"), Timeout, CancellationToken.None);
        await accepting;
        var resized = new TaskCompletionSource();
        client.Resized += () => resized.TrySetResult();
        var running = client.RunAsync(CancellationToken.None);
        await server.ReadAsync(20 + 4 + RfbEncoding.Preferred.Count * 4 + 10);

        await server.Stream.WriteAsync(new byte[] { 0, 0 }.Concat(FakeVncServer.U16(1))
            .Concat(FakeVncServer.Rect(0, 0, 1920, 1080, RfbEncoding.DesktopSize)).ToArray());

        await resized.Task.WaitAsync(Timeout);
        Assert.Equal((1920, 1080), (client.Framebuffer.Width, client.Framebuffer.Height));
        Assert.Equal(new byte[] { 3, 0, 0, 0, 0, 0, 0x07, 0x80, 0x04, 0x38 }, await server.ReadAsync(10));
        client.Dispose();
        await running.WaitAsync(Timeout);
    }

    [Fact]
    public async Task Run_UnknownEncoding_Fails()
    {
        await using var server = new FakeVncServer();
        var accepting = server.AcceptAsync(4, 2);
        using var client = await RfbClient.ConnectAsync("127.0.0.1", server.Port, new VncCredentials("josh", "hunter2"), Timeout, CancellationToken.None);
        await accepting;
        var running = client.RunAsync(CancellationToken.None);

        await server.Stream.WriteAsync(new byte[] { 0, 0 }.Concat(FakeVncServer.U16(1)).Concat(FakeVncServer.Rect(0, 0, 1, 1, 1100)).ToArray());

        await Assert.ThrowsAsync<VncProtocolException>(() => running.WaitAsync(Timeout));
    }

    [Fact]
    public async Task Send_KeyPointerAndClipboard_ReachServer()
    {
        await using var server = new FakeVncServer();
        var accepting = server.AcceptAsync(4, 2);
        using var client = await RfbClient.ConnectAsync("127.0.0.1", server.Port, new VncCredentials("josh", "hunter2"), Timeout, CancellationToken.None);
        await accepting;
        var running = client.RunAsync(CancellationToken.None);
        await server.ReadAsync(20 + 4 + RfbEncoding.Preferred.Count * 4 + 10);

        client.SendKey(0xFF0D, down: true);
        client.SendPointer(300, 200, 1);
        client.SendClipboard("hi\r\n");

        Assert.Equal(new byte[] { 4, 1, 0, 0, 0, 0, 0xFF, 0x0D }, await server.ReadAsync(8));
        Assert.Equal(new byte[] { 5, 1, 0x01, 0x2C, 0x00, 0xC8 }, await server.ReadAsync(6));
        Assert.Equal(new byte[] { 6, 0, 0, 0, 0, 0, 0, 3, (byte)'h', (byte)'i', (byte)'\n' }, await server.ReadAsync(11));
        client.Dispose();
        await running.WaitAsync(Timeout);
    }

    private static byte[] Compress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
            zlib.Flush();
        }
        return output.ToArray();
    }
}

public sealed class FramebufferTests
{
    [Fact]
    public void Copy_OverlappingDownwards_KeepsSourceRows()
    {
        var framebuffer = new Framebuffer(1, 3);
        framebuffer.Put(0, 0, 1, 3, new[] { 1, 2, 3 });

        framebuffer.Copy(0, 0, 0, 1, 1, 2);

        Assert.Equal(new[] { 1, 1, 2 }, framebuffer.Pixels);
    }

    [Fact]
    public void Copy_OverlappingSideways_KeepsSourcePixels()
    {
        var framebuffer = new Framebuffer(3, 1);
        framebuffer.Put(0, 0, 3, 1, new[] { 1, 2, 3 });

        framebuffer.Copy(0, 0, 1, 0, 2, 1);

        Assert.Equal(new[] { 1, 1, 2 }, framebuffer.Pixels);
    }

    [Fact]
    public void Resize_ImpossibleSize_Throws()
    {
        Assert.Throws<VncProtocolException>(() => new Framebuffer(100_000, 100_000));
    }
}
