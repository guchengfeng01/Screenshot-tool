using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace WeChatSnip.Output;

public static class ImageSaver
{
    public static string DefaultFileName(string extension = ".png") =>
        $"截图_{DateTime.Now:yyyyMMdd_HHmmss}{extension}";

    public static void Save(BitmapSource image, string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        BitmapEncoder encoder = path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                                path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
            ? new JpegBitmapEncoder { QualityLevel = 92 }
            : new PngBitmapEncoder();

        encoder.Frames.Add(BitmapFrame.Create(image));

        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
