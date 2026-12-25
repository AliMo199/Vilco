using System.Text;
using Vilco.Application.DesignAssets;

namespace Vilco.UnitTests;

public sealed class ImageInspectorTests
{
    [Fact]
    public void Reads_png_dimensions() => AssertImage(Png(1440, 900), "image/png", 1440, 900);

    [Fact]
    public void Reads_jpeg_dimensions_after_other_segments()
    {
        byte[] jpeg =
        [
            0xFF, 0xD8,
            0xFF, 0xE0, 0x00, 0x10, .. new byte[14],
            0xFF, 0xC4, 0x00, 0x04, 0x00, 0x00,
            0xFF, 0xFF, 0xC2, 0x00, 0x0B, 0x08, 0x03, 0x84, 0x05, 0xA0, .. new byte[20],
        ];
        AssertImage(jpeg, "image/jpeg", 1440, 900);
    }

    [Fact]
    public void Reads_extended_webp_dimensions()
    {
        byte[] webp =
        [
            .. "RIFF"u8, 22, 0, 0, 0, .. "WEBPVP8X"u8, 10, 0, 0, 0,
            0, 0, 0, 0, 0x9F, 0x05, 0x00, 0x83, 0x03, 0x00,
        ];
        AssertImage(webp, "image/webp", 1440, 900);
    }

    [Theory]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>")]
    [InlineData("<!DOCTYPE html><html><body>not an image at all</body></html>")]
    [InlineData("GIF89a_______________________________")]
    [InlineData("%PDF-1.7 _____________________________")]
    [InlineData("short")]
    [InlineData("")]
    public void Rejects_other_content(string text) => AssertRejected(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Rejects_malformed_headers()
    {
        AssertRejected(Png(0, 900));
        AssertRejected(Png(-1, 900));
        AssertRejected([0xFF, 0xD8, .. new byte[40]]);
        AssertRejected([0xFF, 0xD8, 0xFF, 0xE0, 0xFF, 0xFF, .. new byte[40]]);
        AssertRejected([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x00, .. new byte[40]]);

        // The RIFF size claims more data than the file has.
        AssertRejected([.. "RIFF"u8, 0xFF, 0xFF, 0, 0, .. "WEBPVP8X"u8, .. new byte[20]]);
    }

    [Fact]
    public void Survives_random_bytes_behind_valid_signatures()
    {
        var random = new Random(20260101);
        byte[][] signatures = [[0xFF, 0xD8, 0xFF], Png(1, 1)[..16], [.. "RIFF"u8, 40, 0, 0, 0, .. "WEBP"u8]];
        for (var iteration = 0; iteration < 3000; iteration++)
        {
            var tail = new byte[random.Next(0, 200)];
            random.NextBytes(tail);
            ImageInspector.Inspect(new MemoryStream([.. signatures[iteration % signatures.Length], .. tail]));
        }
    }

    [Theory]
    [InlineData("home.png", "home.png")]
    [InlineData("../../etc/passwd", "passwd.png")]
    [InlineData("C:\\temp\\screen.jpg", "screen.png")]
    [InlineData("in\u202Egnp.exe", "ingnp.png")]
    [InlineData("a<b>\"c|?.png", "abc.png")]
    [InlineData("...", "design.png")]
    [InlineData(null, "design.png")]
    public void Sanitizes_file_names(string? input, string expected) =>
        Assert.Equal(expected, FileNames.Sanitize(input, ".png"));

    [Fact]
    public void Limits_file_name_length() =>
        Assert.Equal(255, FileNames.Sanitize(new string('a', 5000), ".png").Length);

    private static byte[] Png(int width, int height) =>
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8,
        (byte)(width >> 24), (byte)(width >> 16), (byte)(width >> 8), (byte)width,
        (byte)(height >> 24), (byte)(height >> 16), (byte)(height >> 8), (byte)height,
        8, 6, 0, 0, 0, .. new byte[8],
    ];

    private static void AssertImage(byte[] content, string mediaType, int width, int height)
    {
        var image = ImageInspector.Inspect(new MemoryStream(content));
        Assert.NotNull(image);
        Assert.Equal((mediaType, width, height), (image.MediaType, image.Width, image.Height));
    }

    private static void AssertRejected(byte[] content) =>
        Assert.Null(ImageInspector.Inspect(new MemoryStream(content)));
}
