using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WeChatSnip.Overlay;

public sealed class MosaicSource
{
    public BitmapSource Image { get; init; } = null!;
    public byte[] Pixels { get; init; } = null!;
    public int Width { get; init; }
    public int Height { get; init; }

    public Color Sample(int x, int y)
    {
        if (Width <= 0 || Height <= 0) return Colors.Black;

        x = Math.Clamp(x, 0, Width - 1);
        y = Math.Clamp(y, 0, Height - 1);
        var index = (y * Width + x) * 4;
        return Color.FromRgb(Pixels[index + 2], Pixels[index + 1], Pixels[index]);
    }
}

public abstract class Annotation
{
    public Color Color { get; set; } = Color.FromRgb(0xFA, 0x51, 0x51);
    public double Thickness { get; set; } = 2.2;

    public abstract void Draw(DrawingContext dc, MosaicSource source);

    /// <summary>整体外框（覆盖层物理像素坐标），用于命中测试和缩放控制点。</summary>
    public abstract Rect Bounds { get; }

    /// <summary>整体平移。</summary>
    public abstract void Move(double dx, double dy);

    /// <summary>把整体从当前外框映射到 target，用于拖动控制点缩放。</summary>
    public abstract void ResizeTo(Rect target);

    public virtual bool HitTest(Point point, double tolerance) =>
        Inflate(Bounds, tolerance).Contains(point);

    protected Brush CreateBrush()
    {
        var brush = new SolidColorBrush(Color);
        brush.Freeze();
        return brush;
    }

    protected Pen CreatePen()
    {
        var pen = new Pen(CreateBrush(), Thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }

    protected static Rect Inflate(Rect rect, double amount)
    {
        if (rect.IsEmpty) return rect;

        return new Rect(
            rect.X - amount,
            rect.Y - amount,
            rect.Width + amount * 2,
            rect.Height + amount * 2);
    }

    protected static Rect BoundsOf(IReadOnlyList<Point> points)
    {
        if (points.Count == 0) return Rect.Empty;

        var minX = double.MaxValue;
        var minY = double.MaxValue;
        var maxX = double.MinValue;
        var maxY = double.MinValue;

        foreach (var point in points)
        {
            if (point.X < minX) minX = point.X;
            if (point.Y < minY) minY = point.Y;
            if (point.X > maxX) maxX = point.X;
            if (point.Y > maxY) maxY = point.Y;
        }

        return new Rect(minX, minY, maxX - minX, maxY - minY);
    }

    /// <summary>把点集从 from 映射到 to。退化的轴（宽或高约等于 0）不缩放，只平移。</summary>
    protected static void MapPoints(List<Point> points, Rect from, Rect to)
    {
        for (var i = 0; i < points.Count; i++)
        {
            points[i] = MapPoint(points[i], from, to);
        }
    }

    protected static Point MapPoint(Point point, Rect from, Rect to)
    {
        var x = from.Width > 0.5
            ? to.X + (point.X - from.X) * (to.Width / from.Width)
            : point.X + (to.X - from.X);

        var y = from.Height > 0.5
            ? to.Y + (point.Y - from.Y) * (to.Height / from.Height)
            : point.Y + (to.Y - from.Y);

        return new Point(x, y);
    }
}

public sealed class RectangleAnnotation : Annotation
{
    public Rect Rect { get; set; }
    public bool Filled { get; set; }

    public override Rect Bounds => Rect;

    public override void Move(double dx, double dy) =>
        Rect = new Rect(Rect.X + dx, Rect.Y + dy, Rect.Width, Rect.Height);

    public override void ResizeTo(Rect target) => Rect = target;

    public override void Draw(DrawingContext dc, MosaicSource source) =>
        dc.DrawRectangle(Filled ? CreateBrush() : null, CreatePen(), Rect);
}

public sealed class EllipseAnnotation : Annotation
{
    public Rect Rect { get; set; }
    public bool Filled { get; set; }

    public override Rect Bounds => Rect;

    public override void Move(double dx, double dy) =>
        Rect = new Rect(Rect.X + dx, Rect.Y + dy, Rect.Width, Rect.Height);

    public override void ResizeTo(Rect target) => Rect = target;

    public override void Draw(DrawingContext dc, MosaicSource source)
    {
        var center = new Point(Rect.X + Rect.Width / 2, Rect.Y + Rect.Height / 2);
        dc.DrawEllipse(Filled ? CreateBrush() : null, CreatePen(), center, Rect.Width / 2, Rect.Height / 2);
    }
}

public sealed class ArrowAnnotation : Annotation
{
    public Point Start { get; set; }
    public Point End { get; set; }

    public double HeadSize => Math.Max(9.0, Thickness * 4.2);

    public override Rect Bounds =>
        Inflate(new Rect(Start, End), HeadSize / 2 + 2);

    public override void Move(double dx, double dy)
    {
        Start = new Point(Start.X + dx, Start.Y + dy);
        End = new Point(End.X + dx, End.Y + dy);
    }

    public override void ResizeTo(Rect target)
    {
        var from = Bounds;
        Start = MapPoint(Start, from, target);
        End = MapPoint(End, from, target);
    }

    public override void Draw(DrawingContext dc, MosaicSource source)
    {
        var brush = CreateBrush();
        var pen = CreatePen();
        dc.DrawLine(pen, Start, End);

        var angle = Math.Atan2(End.Y - Start.Y, End.X - Start.X);
        var head = HeadSize;
        var spread = 0.48;

        var p1 = new Point(
            End.X - head * Math.Cos(angle - spread),
            End.Y - head * Math.Sin(angle - spread));
        var p2 = new Point(
            End.X - head * Math.Cos(angle + spread),
            End.Y - head * Math.Sin(angle + spread));

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(End, isFilled: true, isClosed: true);
            context.LineTo(p1, isStroked: true, isSmoothJoin: false);
            context.LineTo(p2, isStroked: true, isSmoothJoin: false);
        }

        geometry.Freeze();
        dc.DrawGeometry(brush, null, geometry);
    }
}

public sealed class PenAnnotation : Annotation
{
    public List<Point> Points { get; } = new();

    public override Rect Bounds => Inflate(BoundsOf(Points), Thickness / 2 + 2);

    public override void Move(double dx, double dy)
    {
        for (var i = 0; i < Points.Count; i++)
        {
            Points[i] = new Point(Points[i].X + dx, Points[i].Y + dy);
        }
    }

    public override void ResizeTo(Rect target) => MapPoints(Points, Bounds, target);

    public override void Draw(DrawingContext dc, MosaicSource source)
    {
        if (Points.Count < 2) return;

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(Points[0], isFilled: false, isClosed: false);
            for (var i = 1; i < Points.Count; i++)
            {
                context.LineTo(Points[i], isStroked: true, isSmoothJoin: true);
            }
        }

        geometry.Freeze();
        dc.DrawGeometry(null, CreatePen(), geometry);
    }
}

public sealed class MosaicAnnotation : Annotation
{
    public List<Point> Points { get; } = new();
    public int BlockSize { get; set; } = 8;

    public override Rect Bounds => Inflate(BoundsOf(Points), BlockSize);

    public override void Move(double dx, double dy)
    {
        for (var i = 0; i < Points.Count; i++)
        {
            Points[i] = new Point(Points[i].X + dx, Points[i].Y + dy);
        }
    }

    public override void ResizeTo(Rect target) => MapPoints(Points, Bounds, target);

    public override void Draw(DrawingContext dc, MosaicSource source)
    {
        if (Points.Count == 0) return;

        var seen = new HashSet<long>();
        var brushes = new Dictionary<uint, SolidColorBrush>();
        var size = Math.Max(2, BlockSize);

        foreach (var point in Points)
        {
            var x = (int)(Math.Floor(point.X / size) * size);
            var y = (int)(Math.Floor(point.Y / size) * size);
            var key = ((long)x << 32) ^ (uint)y;
            if (!seen.Add(key)) continue;

            var color = source.Sample(x + size / 2, y + size / 2);
            var argb = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;

            if (!brushes.TryGetValue(argb, out var brush))
            {
                brush = new SolidColorBrush(color);
                brush.Freeze();
                brushes[argb] = brush;
            }

            dc.DrawRectangle(brush, null, new Rect(x, y, size, size));
        }
    }
}

public sealed class TextAnnotation : Annotation
{
    private static readonly Typeface FontFace = new(
        new FontFamily("Microsoft YaHei UI"),
        FontStyles.Normal,
        FontWeights.Normal,
        FontStretches.Normal);

    public string Text { get; set; } = string.Empty;
    public Point Position { get; set; }
    public double FontSize { get; set; } = 18;

    public override Rect Bounds
    {
        get
        {
            if (string.IsNullOrEmpty(Text)) return Rect.Empty;

            var formatted = Format();
            return new Rect(Position, new Size(formatted.Width, formatted.Height));
        }
    }

    public override void Move(double dx, double dy) =>
        Position = new Point(Position.X + dx, Position.Y + dy);

    public override void ResizeTo(Rect target)
    {
        var from = Bounds;
        if (from.IsEmpty || from.Width <= 0.5 || from.Height <= 0.5)
        {
            Move(target.X - Position.X, target.Y - Position.Y);
            return;
        }

        var ratio = Math.Max(target.Width / from.Width, target.Height / from.Height);
        if (double.IsNaN(ratio) || double.IsInfinity(ratio) || ratio <= 0) ratio = 1;

        FontSize = Math.Clamp(FontSize * ratio, 8, 240);
        Position = new Point(target.X, target.Y);
    }

    public override void Draw(DrawingContext dc, MosaicSource source)
    {
        if (string.IsNullOrEmpty(Text)) return;
        dc.DrawText(Format(), Position);
    }

    private FormattedText Format() => new(
        Text,
        CultureInfo.CurrentUICulture,
        FlowDirection.LeftToRight,
        FontFace,
        FontSize,
        CreateBrush(),
        1.0);
}

public sealed class EmojiAnnotation : Annotation
{
    private static readonly Typeface EmojiFace = new(
        new FontFamily("Segoe UI Emoji"),
        FontStyles.Normal,
        FontWeights.Normal,
        FontStretches.Normal);

    public string Emoji { get; set; } = "😀";
    public Point Position { get; set; }
    public double FontSize { get; set; } = 32;

    public override Rect Bounds
    {
        get
        {
            if (string.IsNullOrEmpty(Emoji)) return Rect.Empty;

            var formatted = Format();
            return new Rect(Position, new Size(formatted.Width, formatted.Height));
        }
    }

    public override void Move(double dx, double dy) =>
        Position = new Point(Position.X + dx, Position.Y + dy);

    public override void ResizeTo(Rect target)
    {
        var from = Bounds;
        if (from.IsEmpty || from.Width <= 0.5 || from.Height <= 0.5)
        {
            Move(target.X - Position.X, target.Y - Position.Y);
            return;
        }

        var ratio = Math.Max(target.Width / from.Width, target.Height / from.Height);
        if (double.IsNaN(ratio) || double.IsInfinity(ratio) || ratio <= 0) ratio = 1;

        FontSize = Math.Clamp(FontSize * ratio, 10, 300);
        Position = new Point(target.X, target.Y);
    }

    public override void Draw(DrawingContext dc, MosaicSource source)
    {
        if (string.IsNullOrEmpty(Emoji)) return;
        dc.DrawText(Format(), Position);
    }

    private FormattedText Format() => new(
        Emoji,
        CultureInfo.CurrentUICulture,
        FlowDirection.LeftToRight,
        EmojiFace,
        FontSize,
        CreateBrush(),
        1.0);
}

/// <summary>
/// 只负责绘制，不参与命中测试。坐标使用覆盖层所在的物理像素坐标系。
/// </summary>
public sealed class AnnotationLayer : FrameworkElement
{
    public List<Annotation> Items { get; set; } = new();
    public MosaicSource Source { get; set; } = null!;
    public Rect ClipRect { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        if (Source == null || ClipRect.IsEmpty || ClipRect.Width <= 0 || ClipRect.Height <= 0) return;

        dc.PushClip(new RectangleGeometry(ClipRect));
        foreach (var item in Items)
        {
            item.Draw(dc, Source);
        }
        dc.Pop();
    }
}
