using System.Buffers.Binary;
using System.IO.Compression;

namespace FitnessApp.Infrastructure.Strength;

internal static class ExercisePhotoFormat
{
    public const int MaxPhotoBytes = 1024 * 1024;
    public const int MaxSaveBytes = 2 * 1024 * 1024;
    private const int MaxDimension = 512;
    private const int ChunkOverhead = 12;
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = CreateCrcTable();

    public static bool IsSupported(byte[] content)
    {
        ReadOnlySpan<byte> png = content;
        if (png.Length > MaxPhotoBytes || !png.StartsWith(Signature))
        {
            return false;
        }

        var offset = Signature.Length;
        ReadOnlySpan<byte> rgbOptions = [8, 2, 0, 0, 0];
        if (!TryReadChunk(png, ref offset, "IHDR"u8, out var header) ||
            header.Length != 13 || !header[8..].SequenceEqual(rgbOptions))
        {
            return false;
        }

        var width = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(header[4..8]);
        if (width is < 1 or > MaxDimension || height is < 1 or > MaxDimension)
        {
            return false;
        }

        var dataOffset = offset + 8;
        return TryReadChunk(png, ref offset, "IDAT"u8, out var data) && data.Length > 0 &&
            TryReadChunk(png, ref offset, "IEND"u8, out var end) && end.IsEmpty && offset == png.Length &&
            HasCompletePixelData(content, dataOffset, data.Length, (int)width, (int)height);
    }

    private static bool TryReadChunk(ReadOnlySpan<byte> png, ref int offset, ReadOnlySpan<byte> type,
        out ReadOnlySpan<byte> data)
    {
        data = default;
        var chunk = png[offset..];
        if (chunk.Length < ChunkOverhead || !chunk[4..8].SequenceEqual(type))
        {
            return false;
        }

        var length = BinaryPrimitives.ReadUInt32BigEndian(chunk[..4]);
        if (length > chunk.Length - ChunkOverhead)
        {
            return false;
        }

        var checksumOffset = 8 + (int)length;
        var crc = uint.MaxValue;
        foreach (var value in chunk[4..checksumOffset])
        {
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }
        if (~crc != BinaryPrimitives.ReadUInt32BigEndian(chunk.Slice(checksumOffset, 4)))
        {
            return false;
        }

        data = chunk[8..checksumOffset];
        offset += (int)length + ChunkOverhead;
        return true;
    }

    private static bool HasCompletePixelData(byte[] content, int offset, int length, int width, int height)
    {
        using var input = new ExactZlibInput(content, offset, length);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        Span<byte> row = stackalloc byte[1 + width * 3];

        try
        {
            for (var index = 0; index < height; index++)
            {
                zlib.ReadExactly(row);
                if (row[0] != 0)
                {
                    return false;
                }
            }

            return zlib.ReadByte() == -1 && input.Position == input.Length;
        }
        catch (Exception exception) when (exception is EndOfStreamException or InvalidDataException)
        {
            return false;
        }
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint value = 0; value < table.Length; value++)
        {
            var crc = value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xEDB88320u);
            }
            table[value] = crc;
        }

        return table;
    }

    // Deliver the final bytes individually so decoder read-ahead cannot hide trailing data.
    // Read larger blocks before the tail. An ending there still leaves the whole tail unread.
    private sealed class ExactZlibInput : MemoryStream
    {
        private const int ExactTailBytes = 4096;
        private readonly ReadOnlyMemory<byte> compressed;

        public ExactZlibInput(byte[] content, int offset, int length)
            : base(content, offset, length, writable: false)
        {
            compressed = content.AsMemory(offset, length);
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty)
            {
                return 0;
            }

            var position = (int)Position;
            var remaining = compressed.Length - position;
            if (remaining == 0)
            {
                throw new EndOfStreamException();
            }

            var count = Math.Min(buffer.Length, Math.Max(1, remaining - ExactTailBytes));
            compressed.Span.Slice(position, count).CopyTo(buffer);
            Position += count;
            return count;
        }
    }
}
