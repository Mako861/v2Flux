using System.Buffers.Binary;
using ServiceLib.V2Flux.Security;

namespace V2Flux.Tests;

public class SecurityProtocolBrokerTests
{
    [Test]
    public async Task WriteAndReadFrameAsyncRoundTrip()
    {
        using var stream = new MemoryStream();
        const string payload = "{\"Op\":\"protect\",\"PayloadBase64\":\"AQID\"}";
        await SecurityProtocol.WriteFrameAsync(stream, payload, CancellationToken.None);
        stream.Position = 0;

        var read = await SecurityProtocol.ReadFrameAsync(stream, CancellationToken.None);
        await Assert.That(read).IsEqualTo(payload);
    }

    [Test]
    public async Task ReadFrameAsyncRejectsOversizedLength()
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, SecurityProtocol.MaxBrokerFrameBytes + 1);
        using var stream = new MemoryStream(header);

        await Assert.That(async () => await SecurityProtocol.ReadFrameAsync(stream, CancellationToken.None))
            .Throws<InvalidDataException>();
    }

    [Test]
    public async Task ReadFrameAsyncRespectsCancellationTimeoutOnStalledStream()
    {
        using var stream = new StalledReadStream();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.That(async () => await SecurityProtocol.ReadFrameAsync(stream, cts.Token))
            .Throws<OperationCanceledException>();
    }

    private sealed class StalledReadStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
