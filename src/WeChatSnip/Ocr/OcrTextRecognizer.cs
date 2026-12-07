using System;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace WeChatSnip.Ocr;

/// <summary>一次 OCR 的结果。</summary>
public sealed class OcrTextResult
{
    public string Text { get; init; } = string.Empty;
    public string Language { get; init; } = string.Empty;
    public int LineCount { get; init; }
    public bool IsEmpty => Text.Length == 0;
}

/// <summary>
/// 调用 Windows 自带的 OCR 引擎（Windows.Media.Ocr）识别截图里的文字。
/// 纯系统能力：不下载模型、不引入 NuGet 包，离线可用；识别语言取决于系统已安装的语言包。
/// </summary>
public static class OcrTextRecognizer
{
    /// <summary>系统里是否有任何可用的 OCR 语言包。</summary>
    public static bool IsAvailable
    {
        get
        {
            try
            {
                return OcrEngine.AvailableRecognizerLanguages.Count > 0;
            }
            catch
            {
                // 老系统上 WinRT 查询可能抛异常，按不可用处理。
                return false;
            }
        }
    }

    /// <summary>当前会使用的识别语言（用于界面提示）。</summary>
    public static string DescribeLanguage()
    {
        try
        {
            var engine = CreateEngine();
            return engine?.RecognizerLanguage?.DisplayName ?? "未安装";
        }
        catch
        {
            return "未安装";
        }
    }

    public static async Task<OcrTextResult> RecognizeAsync(BitmapSource image)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));

        var engine = CreateEngine()
            ?? throw new InvalidOperationException(
                "系统里没有可用的 OCR 语言包。请打开「设置 → 时间和语言 → 语言和区域」，" +
                "在当前语言的可选功能里添加“光学字符识别”。");

        // 小图（常见于只框了几个字）先放大再识别，肉眼差不多的小字，识别率差很多。
        var prepared = Prepare(image);
        var software = ToSoftwareBitmap(prepared);

        try
        {
            var result = await engine.RecognizeAsync(software);

            var lines = result.Lines
                .Select(line => line.Text.Trim())
                .Where(text => text.Length > 0)
                .ToArray();

            return new OcrTextResult
            {
                Text = string.Join(Environment.NewLine, lines),
                Language = engine.RecognizerLanguage?.DisplayName ?? string.Empty,
                LineCount = lines.Length
            };
        }
        finally
        {
            software.Dispose();
        }
    }

    private static OcrEngine? CreateEngine()
    {
        // 跟随用户语言：中文系统的首选语言就是 zh-Hans，识别中文最准。
        var engine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine != null) return engine;

        foreach (var language in OcrEngine.AvailableRecognizerLanguages)
        {
            engine = OcrEngine.TryCreateFromLanguage(language);
            if (engine != null) return engine;
        }

        return null;
    }

    /// <summary>窄图放大，最多 3 倍，避免把长条图撑得过大。</summary>
    private static BitmapSource Prepare(BitmapSource source)
    {
        const double targetWidth = 360.0;
        if (source.PixelWidth <= 0) return source;
        if (source.PixelWidth >= targetWidth) return source;

        var scale = Math.Min(3.0, targetWidth / source.PixelWidth);
        if (scale <= 1.05) return source;

        var scaled = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        scaled.Freeze();
        return scaled;
    }

    private static SoftwareBitmap ToSoftwareBitmap(BitmapSource source)
    {
        BitmapSource bgra = source;

        if (bgra.Format != PixelFormats.Bgra32)
        {
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            converted.Freeze();
            bgra = converted;
        }

        var stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);

        // OCR 不关心透明通道，用 Ignore 免去预乘换算。
        return SoftwareBitmap.CreateCopyFromBuffer(
            pixels.AsBuffer(),
            BitmapPixelFormat.Bgra8,
            bgra.PixelWidth,
            bgra.PixelHeight,
            BitmapAlphaMode.Ignore);
    }
}
