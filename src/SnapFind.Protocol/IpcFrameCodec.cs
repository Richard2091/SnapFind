using System.Buffers;
using System.Buffers.Binary;
using System.Text.Json;

namespace SnapFind.Protocol;

/// <summary>
/// Length-prefixed (4-byte Int32 LittleEndian) UTF-8 JSON framing over duplex Named Pipe streams.
/// </summary>
public static class IpcFrameCodec
{
    public const int MaxFrameSize = 4 * 1024 * 1024;
    private const int HeaderSize = 4;

    public static async Task WriteEnvelopeAsync(
        Stream stream,
        IpcEnvelope envelope,
        SemaphoreSlim writeLock,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(writeLock);

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(envelope, SnapFindJsonContext.Default.IpcEnvelope);
        if (payload.Length > MaxFrameSize)
        {
            throw new InvalidDataException($"IPC frame size {payload.Length} exceeds maximum {MaxFrameSize} bytes.");
        }

        byte[] frame = ArrayPool<byte>.Shared.Rent(HeaderSize + payload.Length);
        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(0, HeaderSize), payload.Length);
            Buffer.BlockCopy(payload, 0, frame, HeaderSize, payload.Length);

            await writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await stream.WriteAsync(frame.AsMemory(0, HeaderSize + payload.Length), cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                writeLock.Release();
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(frame);
        }
    }

    /// <summary>
    /// Reads a single envelope frame. Returns <c>null</c> only on clean EOF (0 header bytes read).
    /// Throws <see cref="InvalidDataException"/> on truncated frames or oversized lengths.
    /// </summary>
    public static async Task<IpcEnvelope?> ReadEnvelopeAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        byte[] header = new byte[HeaderSize];
        int headerRead = 0;
        while (headerRead < HeaderSize)
        {
            int n = await stream.ReadAsync(header.AsMemory(headerRead, HeaderSize - headerRead), cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                if (headerRead == 0)
                {
                    return null;
                }

                throw new InvalidDataException("Unexpected EOF while reading IPC frame header.");
            }

            headerRead += n;
        }

        int payloadLength = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (payloadLength <= 0 || payloadLength > MaxFrameSize)
        {
            throw new InvalidDataException($"Invalid IPC frame length: {payloadLength}.");
        }

        byte[] payload = ArrayPool<byte>.Shared.Rent(payloadLength);
        try
        {
            int payloadRead = 0;
            while (payloadRead < payloadLength)
            {
                int n = await stream.ReadAsync(payload.AsMemory(payloadRead, payloadLength - payloadRead), cancellationToken).ConfigureAwait(false);
                if (n == 0)
                {
                    throw new InvalidDataException("Unexpected EOF while reading IPC frame payload.");
                }

                payloadRead += n;
            }

            return JsonSerializer.Deserialize(payload.AsSpan(0, payloadLength), SnapFindJsonContext.Default.IpcEnvelope)
                ?? throw new InvalidDataException("IPC frame deserialized to null envelope.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(payload);
        }
    }
}
