namespace ZoomCheck.Vision.Frames;

/// <summary>
/// Replays PNG/JPEG files from a folder in file-name order, looping at the end. Used for the
/// synthetic gallery, tests and offline demos. Files are read, never written or moved.
/// </summary>
public sealed class ImageFolderFrameSource : IFrameSource
{
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg"];
    private readonly string[] _files;
    private readonly long _maxBytes;
    private readonly TimeProvider _clock;
    private int _next;

    public ImageFolderFrameSource(string folderPath, long maxBytes, TimeProvider clock)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            throw new FrameSourceException("The image folder does not exist.");
        }

        _files = Directory.EnumerateFiles(folderPath)
            .Where(path => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (_files.Length == 0)
        {
            throw new FrameSourceException("The image folder has no .png or .jpg files.");
        }

        _maxBytes = maxBytes;
        _clock = clock;
        Label = $"{Path.GetFullPath(folderPath)} · {_files.Length} images";
    }

    public string Kind => "folder";
    public string Label { get; }

    public async Task<VisionFrame> CaptureAsync(CancellationToken cancellationToken)
    {
        var path = _files[_next];
        _next = (_next + 1) % _files.Length;
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FrameSourceException($"{info.Name} was removed from the folder.");
        }
        if (info.Length > _maxBytes)
        {
            throw new FrameSourceException($"{info.Name} is larger than {_maxBytes / 1_000_000} MB; export frames at 1280 px or less.");
        }

        var data = await File.ReadAllBytesAsync(path, cancellationToken);
        if (!ImageHeader.TryRead(data, out var mediaType, out var width, out var height))
        {
            throw new FrameSourceException($"{info.Name} is not a readable PNG or JPEG image.");
        }

        return new VisionFrame(data, mediaType, width, height, _clock.GetUtcNow());
    }
}
