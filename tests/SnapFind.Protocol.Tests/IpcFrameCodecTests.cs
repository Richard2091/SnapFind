using System.Buffers.Binary;
using System.Text;
using SnapFind.Protocol;
using Xunit;

namespace SnapFind.Protocol.Tests;

public sealed class IpcFrameCodecTests
{
    [Fact]
    public async Task RoundTrip_ChineseUtf8SearchEnvelope_PreservesAllFields()
    {
        using var stream = new MemoryStream();
        using var writeLock = new SemaphoreSlim(1, 1);

        var request = new SearchRequest("dy 电影", @"D:\Work", MaxResults: 50, Filter: SearchFilter.Folder);
        var envelope = new IpcEnvelope(
            MessageKind.Request,
            42,
            IpcMethods.Search,
            SnapFindJsonContext.SerializeToElement(request, SnapFindJsonContext.Default.SearchRequest));

        await IpcFrameCodec.WriteEnvelopeAsync(stream, envelope, writeLock);
        stream.Position = 0;

        IpcEnvelope? decoded = await IpcFrameCodec.ReadEnvelopeAsync(stream);
        Assert.NotNull(decoded);
        Assert.Equal(MessageKind.Request, decoded.Kind);
        Assert.Equal(42, decoded.CorrelationId);
        Assert.Equal(IpcMethods.Search, decoded.Method);

        SearchRequest? payload = SnapFindJsonContext.DeserializePayload(decoded.Payload, SnapFindJsonContext.Default.SearchRequest);
        Assert.NotNull(payload);
        Assert.Equal("dy 电影", payload.Query);
        Assert.Equal(@"D:\Work", payload.ScopePath);
        Assert.Equal(50, payload.MaxResults);
        Assert.Equal(SearchFilter.Folder, payload.Filter);
    }

    [Fact]
    public async Task ReadEnvelopeAsync_GracefulEof_ReturnsNull()
    {
        using var stream = new MemoryStream();
        IpcEnvelope? result = await IpcFrameCodec.ReadEnvelopeAsync(stream);
        Assert.Null(result);
    }

    [Fact]
    public async Task ReadEnvelopeAsync_TruncatedHeader_ThrowsInvalidDataException()
    {
        using var stream = new MemoryStream([0x04, 0x00]);
        await Assert.ThrowsAsync<InvalidDataException>(() => IpcFrameCodec.ReadEnvelopeAsync(stream));
    }

    [Fact]
    public async Task ReadEnvelopeAsync_FrameExceeding4Mb_ThrowsInvalidDataException()
    {
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, IpcFrameCodec.MaxFrameSize + 1);
        using var stream = new MemoryStream(header);
        await Assert.ThrowsAsync<InvalidDataException>(() => IpcFrameCodec.ReadEnvelopeAsync(stream));
    }

    [Fact]
    public async Task WriteEnvelopeAsync_OversizedPayload_ThrowsInvalidDataException()
    {
        using var stream = new MemoryStream();
        using var writeLock = new SemaphoreSlim(1, 1);

        string hugeQuery = new('a', IpcFrameCodec.MaxFrameSize + 128);
        var request = new SearchRequest(hugeQuery);
        var envelope = new IpcEnvelope(
            MessageKind.Request,
            1,
            IpcMethods.Search,
            SnapFindJsonContext.SerializeToElement(request, SnapFindJsonContext.Default.SearchRequest));

        await Assert.ThrowsAsync<InvalidDataException>(() => IpcFrameCodec.WriteEnvelopeAsync(stream, envelope, writeLock));
    }

    [Fact]
    public void SearchResultDto_JsonSerialization_OmitsSizeAndModifiedTicks()
    {
        var resp = new SearchResponse([new SearchResultDto("测试.txt", @"C:\Test", false, 900, [[0, 2]])], 1, 0.5);
        byte[] bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(resp, SnapFindJsonContext.Default.SearchResponse);
        string json = Encoding.UTF8.GetString(bytes);

        Assert.DoesNotContain("size", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("modifiedUtcTicks", json, StringComparison.OrdinalIgnoreCase);

        SearchResponse? roundTrip = System.Text.Json.JsonSerializer.Deserialize(bytes, SnapFindJsonContext.Default.SearchResponse);
        Assert.NotNull(roundTrip);
        Assert.Equal("测试.txt", roundTrip.Items[0].Name);
    }
}
