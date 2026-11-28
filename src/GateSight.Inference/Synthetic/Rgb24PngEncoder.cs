using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;

namespace GateSight.Inference.Synthetic;

internal static class Rgb24PngEncoder
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] Encode(ReadOnlySpan<byte> rgb24, int width, int height)
    {
        using var output = new MemoryStream(capacity: (width * height) + 128);
        output.Write(PngSignature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[0..4], width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..8], height);
        ihdr[8] = 8;
        ihdr[9] = 2;
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WriteChunk(output, "IHDR"u8, ihdr);

        byte[] compressedData;
        using (var idatBuffer = new MemoryStream())
        {
            using (var zlib = new ZLibStream(idatBuffer, CompressionLevel.Fastest, leaveOpen: true))
            {
                var rowBytes = width * 3;
                var scanlineLength = rowBytes + 1;
                var rentedScanline = ArrayPool<byte>.Shared.Rent(scanlineLength);
                try
                {
                    var scanline = rentedScanline.AsSpan(0, scanlineLength);
                    scanline[0] = 0;

                    for (var y = 0; y < height; y++)
                    {
                        rgb24.Slice(y * rowBytes, rowBytes).CopyTo(scanline[1..]);
                        zlib.Write(scanline);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rentedScanline);
                }
            }

            compressedData = idatBuffer.ToArray();
        }

        WriteChunk(output, "IDAT"u8, compressedData);
        WriteChunk(output, "IEND"u8, ReadOnlySpan<byte>.Empty);

        return output.ToArray();
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> chunkType, ReadOnlySpan<byte> data)
    {
        Span<byte> lengthBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lengthBytes, data.Length);
        stream.Write(lengthBytes);
        stream.Write(chunkType);
        if (!data.IsEmpty)
        {
            stream.Write(data);
        }

        var crc = ComputeCrc(chunkType, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }

    private static uint ComputeCrc(ReadOnlySpan<byte> chunkType, ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        for (var i = 0; i < chunkType.Length; i++)
        {
            crc = CrcTable[(crc ^ chunkType[i]) & 0xFF] ^ (crc >> 8);
        }

        for (var i = 0; i < data.Length; i++)
        {
            crc = CrcTable[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
