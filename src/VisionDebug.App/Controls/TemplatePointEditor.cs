using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VisionDebug.Core.Models;

namespace VisionDebug.App.Controls;

// 始终在嵌入配方的基准模板上选点，避免在检测图上误选参考坐标。
public sealed class TemplatePointEditor : FrameworkElement
{
    public static readonly DependencyProperty ToolProperty = DependencyProperty.Register(nameof(Tool), typeof(VisionTool), typeof(TemplatePointEditor),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, ToolChanged));
    public VisionTool? Tool { get => (VisionTool?)GetValue(ToolProperty); set => SetValue(ToolProperty, value); }
    private BitmapImage? bitmap;
    public TemplatePointEditor() { ClipToBounds = true; Cursor = Cursors.Cross; }
    private static void ToolChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var editor = (TemplatePointEditor)d;
        if (e.OldValue is VisionTool old) old.PropertyChanged -= editor.Changed;
        if (e.NewValue is VisionTool next) next.PropertyChanged += editor.Changed;
        editor.LoadTemplate();
    }
    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VisionTool.TemplateStatus)) LoadTemplate();
        InvalidateVisual();
    }
    private void LoadTemplate()
    {
        bitmap = null;
        if (Tool?.TemplatePng is { Length: > 0 } png)
        {
            using var stream = new MemoryStream(png);
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream; image.EndInit(); image.Freeze(); bitmap = image;
        }
        InvalidateVisual();
    }
    private Rect ImageRect()
    {
        if (bitmap == null) return Rect.Empty;
        double scale = Math.Min(Math.Max(0, ActualWidth - 16) / bitmap.PixelWidth, Math.Max(0, ActualHeight - 16) / bitmap.PixelHeight);
        double w = bitmap.PixelWidth * scale, h = bitmap.PixelHeight * scale;
        return new Rect((ActualWidth - w) / 2, (ActualHeight - h) / 2, w, h);
    }
    public void SelectTemplatePoint(double x, double y)
    {
        if (Tool == null || bitmap == null) return;
        if (!double.IsFinite(x) || !double.IsFinite(y) || x < 0 || y < 0 || x > bitmap.PixelWidth - 1 || y > bitmap.PixelHeight - 1)
            throw new ArgumentOutOfRangeException(nameof(x), "定位点必须位于模板像素范围内。");
        Tool.OutputOffsetX = x - (bitmap.PixelWidth - 1) / 2.0;
        Tool.OutputOffsetY = y - (bitmap.PixelHeight - 1) / 2.0;
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!IsEnabled || bitmap == null) return;
        var r = ImageRect(); var p = e.GetPosition(this);
        if (!r.Contains(p) || r.Width <= 0 || r.Height <= 0) return;
        SelectTemplatePoint(Math.Clamp((p.X - r.X) * bitmap.PixelWidth / r.Width - .5, 0, bitmap.PixelWidth - 1),
            Math.Clamp((p.Y - r.Y) * bitmap.PixelHeight / r.Height - .5, 0, bitmap.PixelHeight - 1));
        e.Handled = true;
    }
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(15, 23, 42)), null, new Rect(RenderSize));
        if (bitmap == null)
        {
            dc.DrawText(new FormattedText("建立模板后可在这里选点", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), 12, Brushes.LightGray, VisualTreeHelper.GetDpi(this).PixelsPerDip), new Point(10, 12));
            return;
        }
        var r = ImageRect(); dc.DrawImage(bitmap, r);
        double x = r.X + (bitmap.PixelWidth / 2.0 + Tool!.OutputOffsetX) * r.Width / bitmap.PixelWidth;
        double y = r.Y + (bitmap.PixelHeight / 2.0 + Tool.OutputOffsetY) * r.Height / bitmap.PixelHeight;
        if (!double.IsFinite(x) || !double.IsFinite(y)) return;
        var pen = new Pen(Brushes.HotPink, 2);
        dc.DrawLine(pen, new Point(x - 9, y), new Point(x + 9, y));
        dc.DrawLine(pen, new Point(x, y - 9), new Point(x, y + 9));
        dc.DrawEllipse(null, pen, new Point(x, y), 4, 4);
    }
}
