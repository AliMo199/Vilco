using System.Buffers.Binary;

namespace Vilco.Application.DesignAssets;

public sealed record ImageInfo(string MediaType, string Extension, int Width, int Height);

/// <summary>
/// Identifies PNG, JPEG and WebP from their bytes and reads dimensions without decoding pixels.
/// The API never decodes untrusted images; that belongs to the isolated design processor.
/// </summary>
public static class ImageInspector
{
    private const int MaxJpegSegments = 2000;

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Returns null when the content is not a supported, well-formed image header.</summary>
    public static ImageInfo? Inspect(Stream content)
    {
        content.Position = 0;
        var header = new byte[30];
        var length = content.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        if (length < header.Length)
        {
            return null;
        }

        var info = ReadPng(header) ?? ReadWebP(header, content.Length);
        if (info is null && header[0] == 0xFF && header[1] == 0xD8)
        {
            info = ReadJpeg(content);
        }

        return info is { Width: > 0, Height: > 0 } ? info : null;
    }

    private static ImageInfo? ReadPng(ReadOnlySpan<byte> header)
    {
        if (!header.StartsWith(PngSignature)
            || BinaryPrimitives.ReadUInt32BigEndian(header[8..]) != 13
            || !header.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            return null;
        }

        return new ImageInfo(
            "image/png",
            ".png",
            BinaryPrimitives.ReadInt32BigEndian(header[16..]),
            BinaryPrimitives.ReadInt32BigEndian(header[20..]));
    }

    private static ImageInfo? ReadWebP(ReadOnlySpan<byte> header, long streamLength)
    {
        if (!header.StartsWith("RIFF"u8)
            || !header.Slice(8, 4).SequenceEqual("WEBP"u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) + 8L > streamLength)
        {
            return null;
        }

        var format = header.Slice(12, 4);
        if (format.SequenceEqual("VP8 "u8) && header.Slice(23, 3).SequenceEqual((ReadOnlySpan<byte>)[0x9D, 0x01, 0x2A]))
        {
            return WebP(
                BinaryPrimitives.ReadUInt16LittleEndian(header[26..]) & 0x3FFF,
                BinaryPrimitives.ReadUInt16LittleEndian(header[28..]) & 0x3FFF);
        }

        if (format.SequenceEqual("VP8L"u8) && header[20] == 0x2F)
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(header[21..]);
            return WebP((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
        }

        if (format.SequenceEqual("VP8X"u8))
        {
            return WebP(ReadUInt24(header[24..]) + 1, ReadUInt24(header[27..]) + 1);
        }

        return null;
    }

    private static ImageInfo WebP(int width, int height) => new("image/webp", ".webp", width, height);

    private static int ReadUInt24(ReadOnlySpan<byte> bytes) => bytes[0] | (bytes[1] << 8) | (bytes[2] << 16);

    private static ImageInfo? ReadJpeg(Stream content)
    {
        content.Position = 2;
        Span<byte> buffer = stackalloc byte[5];
        for (var segment = 0; segment < MaxJpegSegments; segment++)
        {
            if (content.ReadByte() != 0xFF)
            {
                return null;
            }

            int marker;
            do
            {
                marker = content.ReadByte();
            }
            while (marker == 0xFF);

            if (content.ReadAtLeast(buffer[..2], 2, throwOnEndOfStream: false) < 2)
            {
                return null;
            }

            var segmentLength = BinaryPrimitives.ReadUInt16BigEndian(buffer);
            if (segmentLength < 2 || marker is 0xD9 or 0xDA)
            {
                return null;
            }

            // Start-of-frame markers, excluding DHT (C4), JPG (C8) and DAC (CC).
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                if (content.ReadAtLeast(buffer, 5, throwOnEndOfStream: false) < 5)
                {
                    return null;
                }

                return new ImageInfo(
                    "image/jpeg",
                    ".jpg",
                    BinaryPrimitives.ReadUInt16BigEndian(buffer[3..]),
                    BinaryPrimitives.ReadUInt16BigEndian(buffer[1..]));
            }

            content.Position += segmentLength - 2;
        }

        return null;
    }
}
