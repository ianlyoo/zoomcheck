using System.Buffers.Binary;
using System.IO.Compression;
using ZoomCheck.Vision.Frames;

namespace ZoomCheck.Vision.Tests;

public sealed class FrameTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("zoomcheck-vision-frames");
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 11, 27, 5, 0, 0, TimeSpan.Zero));

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void Png_encoder_writes_a_valid_png_that_round_trips_the_pixels()
    {
        const int width = 5, height = 3;
        var bgra = new byte[width * height * 4];
        for (var i = 0; i < bgra.Length; i++) bgra[i] = (byte)(i * 7);

        var png = PngEncoder.EncodeBgra(width, height, bgra, width * 4);

        Assert.True(ImageHeader.TryRead(png, out var type, out var w, out var h));
        Assert.Equal(("image/png", width, height), (type, w, h));
        var offset = 8;
        var chunks = new List<string>();
        byte[]? idat = null;
        while (offset < png.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
            var chunkType = png.AsSpan(offset + 4, 4);
            var data = png.AsSpan(offset + 8, length);
            Assert.Equal(PngEncoder.Crc32(chunkType, data), BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset + 8 + length)));
            chunks.Add(System.Text.Encoding.ASCII.GetString(chunkType));
            if (chunks[^1] == "IDAT") idat = data.ToArray();
            offset += 12 + length;
        }
        Assert.Equal(["IHDR", "IDAT", "IEND"], chunks);

        using var inflated = new MemoryStream();
        using (var zlib = new ZLibStream(new MemoryStream(idat!), CompressionMode.Decompress)) zlib.CopyTo(inflated);
        var raw = inflated.ToArray();
        Assert.Equal((width * 3 + 1) * height, raw.Length);
        for (var y = 0; y < height; y++)
        {
            var row = raw.AsSpan(y * (width * 3 + 1));
            Assert.Equal(1, row[0]);
            var previous = new byte[3];
            for (var x = 0; x < width; x++)
            {
                var rgb = new byte[3];
                for (var c = 0; c < 3; c++) rgb[c] = (byte)(row[1 + x * 3 + c] + (x == 0 ? 0 : previous[c]));
                var source = y * width * 4 + x * 4;
                Assert.Equal(new[] { bgra[source + 2], bgra[source + 1], bgra[source] }, rgb);
                previous = rgb;
            }
        }
    }

    [Fact]
    public void Image_header_reads_jpeg_dimensions()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x02, 0xD0, 0x05, 0x00, 0x03, 0, 0, 0, 0];
        Assert.True(ImageHeader.TryRead(jpeg, out var type, out var width, out var height));
        Assert.Equal(("image/jpeg", 1280, 720), (type, width, height));
        Assert.False(ImageHeader.TryRead("GIF89a......"u8, out _, out _, out _));
    }

    [Fact]
    public async Task Folder_source_replays_images_in_name_order_and_loops()
    {
        File.WriteAllBytes(Path.Combine(_folder.FullName, "frame-02.png"), TestImages.Png(200, 100));
        File.WriteAllBytes(Path.Combine(_folder.FullName, "frame-01.png"), TestImages.Png(100, 100));
        File.WriteAllText(Path.Combine(_folder.FullName, "notes.txt"), "ignored");
        var source = new ImageFolderFrameSource(_folder.FullName, 4_000_000, _clock);

        var widths = new List<int>();
        for (var i = 0; i < 3; i++) widths.Add((await source.CaptureAsync(default)).Width);

        Assert.Equal([100, 200, 100], widths);
        Assert.EndsWith("· 2 images", source.Label);
        Assert.Equal("folder", source.Kind);
    }

    [Fact]
    public async Task Folder_source_refuses_missing_empty_oversized_and_non_image_files()
    {
        Assert.Throws<FrameSourceException>(() => new ImageFolderFrameSource(Path.Combine(_folder.FullName, "nope"), 4_000_000, _clock));
        Assert.Throws<FrameSourceException>(() => new ImageFolderFrameSource(_folder.FullName, 4_000_000, _clock));

        File.WriteAllBytes(Path.Combine(_folder.FullName, "a.png"), TestImages.Png(400, 400));
        File.WriteAllText(Path.Combine(_folder.FullName, "b.jpg"), "not really a jpeg");
        var tight = new ImageFolderFrameSource(_folder.FullName, 100, _clock);
        await Assert.ThrowsAsync<FrameSourceException>(() => tight.CaptureAsync(default));
        var source = new ImageFolderFrameSource(_folder.FullName, 4_000_000, _clock);
        await source.CaptureAsync(default);
        var error = await Assert.ThrowsAsync<FrameSourceException>(() => source.CaptureAsync(default));
        Assert.Contains("not a readable PNG or JPEG", error.Message);
    }

    [Fact]
    public void Discarding_a_frame_zeroes_its_pixels_and_blocks_reuse()
    {
        var data = TestImages.Png(64, 64);
        var frame = new VisionFrame(data, "image/png", 64, 64, _clock.GetUtcNow());
        frame.Discard();
        Assert.All(data, value => Assert.Equal(0, value));
        Assert.Throws<ObjectDisposedException>(() => frame.ToDataUri());
    }

    [Theory]
    [InlineData(1920, 1080, 1280, 1280, 720)]
    [InlineData(3840, 2160, 1280, 1280, 720)]
    [InlineData(1024, 768, 1280, 1024, 768)]
    [InlineData(2560, 1600, 1280, 1280, 800)]
    public void Screen_frames_are_scaled_down_to_the_maximum_width(int width, int height, int max, int expectedWidth, int expectedHeight)
        => Assert.Equal((expectedWidth, expectedHeight), WindowsScreenRegionFrameSource.TargetSize(new ScreenRegion(0, 0, width, height), max));

    [Fact]
    public async Task Windows_screen_capture_produces_a_downscaled_png_of_the_region()
    {
        if (!OperatingSystem.IsWindows() || !Environment.UserInteractive)
        {
            return; // GDI capture needs a visible Windows desktop (CI: windows-latest); a service or SSH session has none.
        }

        var source = new WindowsScreenRegionFrameSource(new ScreenRegion(0, 0, 640, 480), 320, _clock);
        var frame = await source.CaptureAsync(default);
        Assert.Equal(("image/png", 320, 240), (frame.MediaType, frame.Width, frame.Height));
        Assert.True(ImageHeader.TryRead(frame.Data, out _, out var width, out var height));
        Assert.Equal((320, 240), (width, height));
    }
}
