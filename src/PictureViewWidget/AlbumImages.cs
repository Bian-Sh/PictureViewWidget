using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;

namespace PictureViewWidget;

internal sealed record AlbumFile(string FullPath, string Name, bool Recognized);
internal sealed record Photo(BitmapSource Bitmap, Size OriginalSize);

internal static class AlbumImages
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".apng", ".bmp", ".dib", ".gif", ".tiff", ".tif",
        ".ico", ".cur", ".webp", ".avif", ".heic", ".heif", ".jxl", ".jp2", ".j2k", ".j2c", ".jpc",
        ".tga", ".dds", ".psd", ".psb", ".pnm", ".ppm", ".pgm", ".pbm", ".pam", ".qoi", ".pcx",
        ".dng", ".cr2", ".cr3", ".nef", ".arw", ".rw2", ".orf", ".raf", ".exr", ".hdr", ".wdp", ".jxr"
    };

    private static readonly SemaphoreSlim Decoders = new(2);
    private static readonly Lazy<bool> DecoderReady = new(() =>
    {
        var configuration = ImageMagick.Configuration.ConfigurationFiles.Default;
        configuration.Policy.Data = """
            <policymap>
              <policy domain="delegate" rights="none" pattern="*" />
              <policy domain="module" rights="none" pattern="{PDF,PS,PS2,PS3,EPS,XPS,SVG,MSVG,MVG,MSL,URL,HTTPS,HTTP,FTP,INLINE,VID,VIDEO}" />
            </policymap>
            """;
        MagickNET.Initialize(configuration);
        ResourceLimits.Width = 32768;
        ResourceLimits.Height = 32768;
        ResourceLimits.Memory = 512ul * 1024 * 1024;
        ResourceLimits.Disk = 0;
        ResourceLimits.Thread = 2;
        return true;
    });

    public static IReadOnlyList<AlbumFile> Scan(string? directory, bool recursive, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return [];

        var files = new List<AlbumFile>();
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = recursive,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
                MaxRecursionDepth = 64
            };
            foreach (var path in Directory.EnumerateFiles(directory, "*", options))
            {
                cancellation.ThrowIfCancellationRequested();
                if (Extensions.Contains(Path.GetExtension(path)))
                    files.Add(new AlbumFile(path, Path.GetRelativePath(directory, path), Recognize(path)));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 目录在扫描期间失效时保留已读取的文件。
        }

        files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        return files;
    }

    public static AlbumFile[] Browsable(IEnumerable<AlbumFile> files, ISet<string> excluded) =>
        files.Where(file => file.Recognized && !excluded.Contains(file.Name)).ToArray();

    public static Photo? Read(string file, uint maxEdge, CancellationToken cancellation)
    {
        Decoders.Wait(cancellation);
        try
        {
            _ = DecoderReady.Value;
            using var stream = Open(file);
            if (UsesWic(file))
                return ReadWic(stream, maxEdge);

            using var image = new MagickImage(stream, ReadSettings(file));
            image.AutoOrient();
            var original = new Size(image.Width, image.Height);
            if (image.Width > maxEdge || image.Height > maxEdge)
                image.Resize(maxEdge, maxEdge);

            cancellation.ThrowIfCancellationRequested();
            if (!image.TransformColorSpace(ColorProfiles.SRGB))
                image.ColorSpace = ColorSpace.sRGB;
            using var pixels = image.GetPixelsUnsafe();
            var rgba = pixels.ToByteArray(PixelMapping.BGRA);
            if (rgba is null)
                return null;
            var bitmap = BitmapSource.Create((int)image.Width, (int)image.Height, 96, 96,
                PixelFormats.Bgra32, null, rgba, checked((int)image.Width * 4));
            bitmap.Freeze();
            return new Photo(bitmap, original);
        }
        catch (Exception error) when (Unreadable(error))
        {
            return null;
        }
        finally
        {
            Decoders.Release();
        }
    }

    public static Photo ColorCard()
    {
        const int width = 1200, height = 800;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brush("#151615"), null, new Rect(0, 0, width, height));
            var colors = new[] { "#F0D2A2", "#CC633F", "#F4EADF", "#587B6C", "#CE9B44", "#8AB5C5",
                "#232E46", "#714365", "#897E6D", "#AAAFA7", "#BF9C72", "#294941" };
            for (var i = 0; i < colors.Length; i++)
            {
                var x = i % 4 * 300;
                var y = i / 4 * 232;
                dc.DrawRectangle(Brush(colors[i]), null, new Rect(x, y, 300, 232));
                var label = new FormattedText($"{i + 1:00}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 28, i is 1 or 3 or 6 or 7 or 11 ? Brushes.White : Brushes.Black, 1);
                dc.DrawText(label, new Point(x + 22, y + 182));
            }
            for (var step = 0; step < 12; step++)
            {
                var value = (byte)(step * 255 / 11);
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(value, value, value)), null,
                    new Rect(step * 100, 696, 100, 104));
            }
        }
        var result = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return new Photo(result, new Size(width, height));
    }

    private static bool Recognize(string path)
    {
        try
        {
            _ = DecoderReady.Value;
            using var stream = Open(path);
            return UsesWic(path) ? ReadWic(stream, 64) is not null :
                new MagickImageInfo(stream, ReadSettings(path)) is { Width: > 0 and <= 32768, Height: > 0 and <= 32768 } info &&
                (long)info.Width * info.Height <= 100_000_000;
        }
        catch (Exception error) when (Unreadable(error))
        {
            return false;
        }
    }

    private static MagickReadSettings ReadSettings(string path)
    {
        var settings = new MagickReadSettings { FrameIndex = 0, FrameCount = 1 };
        settings.Format = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".ico" => MagickFormat.Ico,
            ".cur" => MagickFormat.Cur,
            ".tga" => MagickFormat.Tga,
            _ => MagickFormat.Unknown
        };
        return settings;
    }

    private static bool UsesWic(string path) => Path.GetExtension(path).ToLowerInvariant() is ".jxr" or ".wdp";

    private static Photo? ReadWic(Stream stream, uint maxEdge)
    {
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand).Frames[0];
        var size = new Size(frame.PixelWidth, frame.PixelHeight);
        if (size.Width > 32768 || size.Height > 32768 || size.Width * size.Height > 100_000_000)
            return null;

        var transform = Math.Min(1d, maxEdge / Math.Max(size.Width, size.Height));
        BitmapSource bitmap = BitmapFrame.Create(new TransformedBitmap(frame, new ScaleTransform(transform, transform)));
        var stride = (bitmap.PixelWidth * bitmap.Format.BitsPerPixel + 7) / 8;
        var bytes = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(bytes, stride, 0);
        bitmap = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, 96, 96, bitmap.Format, bitmap.Palette, bytes, stride);
        bitmap.Freeze();
        return new Photo(bitmap, size);
    }

    private static FileStream Open(string file) => File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
    private static bool Unreadable(Exception error) => error is IOException or UnauthorizedAccessException or
        MagickException or FormatException or NotSupportedException or ArgumentException;
}
