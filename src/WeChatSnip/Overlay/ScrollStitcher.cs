using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WeChatSnip.Overlay;

/// <summary>
/// 把连续抓到的屏幕帧按垂直重叠区域拼成一张长图。
/// 帧坐标都是选区内的物理像素。
/// </summary>
public sealed class ScrollStitcher
{
    private readonly int _width;
    private readonly int _height;
    private readonly int _maxHeight;
    private readonly WriteableBitmap _canvas;
    private byte[]? _previousGray;
    private int _currentHeight;

    public int Width => _width;
    public int Height => _height;
    public int CurrentHeight => _currentHeight;
    public int MaxHeight => _maxHeight;
    public bool IsFull => _currentHeight >= _maxHeight;

    public ScrollStitcher(int width, int height, int maxHeight = 20000)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        _width = width;
        _height = height;
        _maxHeight = Math.Max(height, maxHeight);
        _canvas = new WriteableBitmap(width, _maxHeight, 96, 96, PixelFormats.Bgra32, null);
    }

    /// <summary>
    /// 加入一帧。返回 true 表示有新的内容被拼接到长图里。
    /// </summary>
    public bool AddFrame(BitmapSource frame, out int appendedRows)
    {
        appendedRows = 0;

        var bytes = ToBgra32(frame);
        if (bytes == null) return false;

        var gray = ToGray(bytes);

        if (_previousGray == null)
        {
            _canvas.WritePixels(new Int32Rect(0, 0, _width, _height), bytes, _width * 4, 0);
            _currentHeight = _height;
            appendedRows = _height;   // 首帧整帧都算新增，调用方拿到的行数和画布高度一致
            _previousGray = gray;
            return true;
        }

        if (FramesAlmostEqual(_previousGray, gray))
        {
            _previousGray = gray;
            return false;
        }

        var offset = FindOffset(_previousGray, gray);
        if (offset < 4)
        {
            _previousGray = gray;
            return false;
        }

        if (IsFull)
        {
            _previousGray = gray;
            return false;
        }

        var rows = Math.Min(offset, _maxHeight - _currentHeight);
        if (rows <= 0)
        {
            _previousGray = gray;
            return false;
        }

        _canvas.WritePixels(
            new Int32Rect(0, _currentHeight, _width, rows),
            bytes,
            _width * 4,
            (_height - rows) * _width * 4);

        _currentHeight += rows;
        appendedRows = rows;
        _previousGray = gray;
        return true;
    }

    /// <summary>生成预览用的缩小图。</summary>
    public BitmapSource CreatePreview(int maxWidth, int maxHeight)
    {
        var sourceHeight = Math.Max(1, _currentHeight);
        var scale = Math.Min(maxWidth / (double)_width, maxHeight / (double)sourceHeight);
        scale = Math.Min(scale, 1.0);

        var previewWidth = Math.Max(1, (int)Math.Round(_width * scale));
        var previewHeight = Math.Max(1, (int)Math.Round(sourceHeight * scale));

        var crop = new CroppedBitmap(_canvas,
            new Int32Rect(0, 0, _width, sourceHeight));

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(crop, new Rect(0, 0, previewWidth, previewHeight));
        }

        var bitmap = new RenderTargetBitmap(previewWidth, previewHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>生成最终的长图。</summary>
    public BitmapSource CreateFinal()
    {
        var height = Math.Max(1, _currentHeight);
        var stride = _width * 4;
        var pixels = new byte[stride * height];

        _canvas.CopyPixels(new Int32Rect(0, 0, _width, height), pixels, stride, 0);

        var bitmap = BitmapSource.Create(_width, height, 96, 96,
            PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    private byte[]? ToBgra32(BitmapSource frame)
    {
        BitmapSource source = frame;

        if (frame.Format != PixelFormats.Bgra32)
        {
            var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            converted.Freeze();
            source = converted;
        }

        if (source.PixelWidth != _width || source.PixelHeight != _height) return null;

        var stride = _width * 4;
        var bytes = new byte[stride * _height];
        source.CopyPixels(bytes, stride, 0);
        return bytes;
    }

    private byte[] ToGray(byte[] bgra)
    {
        var gray = new byte[_width * _height];

        for (var i = 0; i < gray.Length; i++)
        {
            var offset = i * 4;
            var b = bgra[offset];
            var g = bgra[offset + 1];
            var r = bgra[offset + 2];
            gray[i] = (byte)((r * 30 + g * 59 + b * 11) / 100);
        }

        return gray;
    }

    private bool FramesAlmostEqual(byte[] previous, byte[] current)
    {
        long diff = 0;
        var count = 0;

        for (var i = 0; i < previous.Length; i += 16)
        {
            diff += Math.Abs(previous[i] - current[i]);
            count++;
        }

        return count > 0 && diff / (double)count < 0.8;
    }

    /// <summary>
    /// 用上一帧底部的一条横带，在当前帧里搜索它的垂直位置。
    /// 返回内容向上滚动的像素数（即新内容高度）。
    /// </summary>
    private int FindOffset(byte[] previous, byte[] current)
    {
        var stripHeight = Math.Min(64, Math.Max(16, _height / 5));
        var footer = Math.Min(16, _height / 10);
        var stripTop = _height - stripHeight - footer;

        if (stripTop < 8) return 0;

        var xStep = Math.Max(1, _width / 180);
        var yStep = Math.Max(1, stripHeight / 20);

        byte min = 255, max = 0;
        for (var y = 0; y < stripHeight; y += yStep)
        {
            var row = (stripTop + y) * _width;
            for (var x = 0; x < _width; x += xStep)
            {
                var value = previous[row + x];
                if (value < min) min = value;
                if (value > max) max = value;
            }
        }

        // 纯色横带没有可用于匹配的纹理。
        if (max - min < 8) return 0;

        var bestScore = double.MaxValue;
        var bestOffset = 0;

        for (var offset = 4; offset <= stripTop; offset++)
        {
            var newTop = stripTop - offset;
            if (newTop < 0) break;

            long diff = 0;
            var count = 0;

            for (var y = 0; y < stripHeight; y += yStep)
            {
                var previousRow = (stripTop + y) * _width;
                var currentRow = (newTop + y) * _width;

                for (var x = 0; x < _width; x += xStep)
                {
                    diff += Math.Abs(previous[previousRow + x] - current[currentRow + x]);
                    count++;
                }
            }

            var score = count == 0 ? double.MaxValue : diff / (double)count;
            if (score < bestScore)
            {
                bestScore = score;
                bestOffset = offset;
            }
        }

        if (bestScore > 12) return 0;
        return bestOffset;
    }
}
