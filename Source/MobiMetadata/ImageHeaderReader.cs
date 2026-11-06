using static System.Buffers.Binary.BinaryPrimitives;

namespace MobiMetadata;

public partial class MobiMetadata
{
    public Task<ImageDimensions?> GetResourceImageDimensionsAsync(uint resourceIndex, CancellationToken cancellationToken = default) =>
        GetResourceImageDimensionsAsync(resourceIndex, true, cancellationToken);

    public async Task<ImageDimensions?> GetResourceImageDimensionsAsync(uint resourceIndex, bool preferHd, CancellationToken cancellationToken = default)
    {
        using var image = await OpenResourceImageStreamAsync(resourceIndex, preferHd, cancellationToken).ConfigureAwait(false);
        return image == null ? null : await new ImageHeaderReader().ReadAsync(image, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class ImageHeaderReader
{
    private ImageDimensions? Size(long width, long height) => width is > 0 and <= int.MaxValue && height is > 0 and <= int.MaxValue
        ? new((int)width, (int)height) : null;

    internal async Task<ImageDimensions?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[Math.Min(stream.Length, 32)];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        if (header.Length < 10) return null;
        if (header[0] == 255 && header[1] == 216) return await JpegAsync(stream, cancellationToken).ConfigureAwait(false);
        if (header.AsSpan().StartsWith("GIF"u8)) return Size(ReadUInt16LittleEndian(header.AsSpan(6)), ReadUInt16LittleEndian(header.AsSpan(8)));
        if (header.Length >= 24 && header.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            return Size(ReadUInt32BigEndian(header.AsSpan(16)), ReadUInt32BigEndian(header.AsSpan(20)));
        if (header.Length >= 26 && header.AsSpan().StartsWith("BM"u8))
        {
            var dib = ReadUInt32LittleEndian(header.AsSpan(14));
            if (dib == 12) return Size(ReadUInt16LittleEndian(header.AsSpan(18)), ReadUInt16LittleEndian(header.AsSpan(20)));
            if (dib >= 40) return Size(ReadInt32LittleEndian(header.AsSpan(18)), Math.Abs((long)ReadInt32LittleEndian(header.AsSpan(22))));
        }
        if (header.Length >= 25 && header.AsSpan(8, 4).SequenceEqual("WEBP"u8))
        {
            var kind = header.AsSpan(12, 4);
            if (kind.SequenceEqual("VP8L"u8) && header[20] == 47)
            {
                var packed = ReadUInt32LittleEndian(header.AsSpan(21));
                return Size(1 + (packed & 16383), 1 + ((packed >> 14) & 16383));
            }
            if (header.Length < 30) return null;
            if (kind.SequenceEqual("VP8X"u8)) return Size(1 + UInt24(header.AsSpan(24)), 1 + UInt24(header.AsSpan(27)));
            if (kind.SequenceEqual("VP8 "u8)) return Size(ReadUInt16LittleEndian(header.AsSpan(26)) & 16383, ReadUInt16LittleEndian(header.AsSpan(28)) & 16383);
        }
        return null;
    }

    private int UInt24(ReadOnlySpan<byte> data) => data[0] | data[1] << 8 | data[2] << 16;

    private async Task<ImageDimensions?> JpegAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[9];
        stream.Position = 2;
        for (var count = 0; count < 512 && stream.Position <= stream.Length - 9; count++)
        {
            await stream.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (buffer[0] != 255) return null;
            var marker = buffer[1];
            if (marker is 0xda or 0xd9) return null;
            if (marker == 255) { stream.Position -= 8; continue; }
            if (marker is 1 or >= 0xd0 and <= 0xd7) { stream.Position -= 7; continue; }
            var length = ReadUInt16BigEndian(buffer.AsSpan(2));
            if (length < 2 || length > stream.Length - stream.Position + 7) return null;
            if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc))
                return length >= 8 ? Size(ReadUInt16BigEndian(buffer.AsSpan(7)), ReadUInt16BigEndian(buffer.AsSpan(5))) : null;
            stream.Position += length - 7;
        }
        return null;
    }
}
