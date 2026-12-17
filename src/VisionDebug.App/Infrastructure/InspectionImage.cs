using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VisionDebug.Core.Services;

namespace VisionDebug.App.Infrastructure;

internal static class InspectionImage
{
    internal static BitmapSource Annotate(BitmapSource image, InspectionResult result)
    {
        int width = image.PixelWidth, height = image.PixelHeight;
        var visual = new DrawingVisual();
        double font = Math.Clamp(width / 100.0, 12, 32);
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawImage(image, new Rect(0, 0, width, height));
            foreach (var overlay in result.Overlays)
            {
                if (overlay.Points.Length < 2 || overlay.Points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) continue;
                var brush = (Brush)new BrushConverter().ConvertFromString(overlay.Color)!;
                var pen = new Pen(brush, Math.Max(1, font / 10));
                Point PointAt(int i) => new(overlay.Points[i].X, overlay.Points[i].Y);
                for (int i = 1; i < overlay.Points.Length; i++) drawing.DrawLine(pen, PointAt(i - 1), PointAt(i));
                if (overlay.Closed) drawing.DrawLine(pen, PointAt(overlay.Points.Length - 1), PointAt(0));
                var point = PointAt(0);
                if (overlay.Label.Length > 0 && point.X >= -font && point.X < width && point.Y >= -font && point.Y < height)
                    Label(overlay.Label, point.X, point.Y - font * 1.5, brush);
            }
            Label(result.Verdict.Label(), 6, 6, result.Verdict switch
            {
                InspectionVerdict.Ok => Brushes.LightGreen, InspectionVerdict.Ng => Brushes.LightPink,
                InspectionVerdict.Error => Brushes.Gold, _ => Brushes.WhiteSmoke
            });

            void Label(string text, double x, double y, Brush brush)
            {
                var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Microsoft YaHei UI"), font, brush, 1)
                {
                    MaxTextWidth = Math.Max(1, width - 10), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
                };
                x = Math.Clamp(x, 0, Math.Max(0, width - formatted.Width - 8));
                y = Math.Clamp(y, 0, Math.Max(0, height - formatted.Height - 4));
                drawing.DrawRectangle(Brushes.DarkSlateGray, null, new Rect(x, y, formatted.Width + 8, formatted.Height + 4));
                drawing.DrawText(formatted, new Point(x + 4, y + 2));
            }
        }
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }

    internal static byte[] Png(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var bytes = new MemoryStream();
        encoder.Save(bytes);
        return bytes.ToArray();
    }
}
