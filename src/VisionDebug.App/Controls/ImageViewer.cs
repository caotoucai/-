using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VisionDebug.Core.Models;
using VisionDebug.Core.Services;
using CvRect = OpenCvSharp.Rect;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;

namespace VisionDebug.App.Controls;

// 原图坐标与屏幕坐标只在此控件转换，算法和配方始终使用原图像素坐标。
public sealed class ImageViewer : FrameworkElement
{
    public static readonly DependencyProperty ImageProperty = DependencyProperty.Register(nameof(Image), typeof(BitmapSource), typeof(ImageViewer), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, ImageChanged));
    public static readonly DependencyProperty OverlaysProperty = DependencyProperty.Register(nameof(Overlays), typeof(IReadOnlyList<ImageOverlay>), typeof(ImageViewer), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ToolProperty = DependencyProperty.Register(nameof(Tool), typeof(VisionTool), typeof(ImageViewer), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, ToolChanged));
    public BitmapSource? Image { get => (BitmapSource?)GetValue(ImageProperty); set => SetValue(ImageProperty, value); }
    public IReadOnlyList<ImageOverlay>? Overlays { get => (IReadOnlyList<ImageOverlay>?)GetValue(OverlaysProperty); set => SetValue(OverlaysProperty, value); }
    public VisionTool? Tool { get => (VisionTool?)GetValue(ToolProperty); set => SetValue(ToolProperty, value); }
    public string? DrawTarget { get; private set; }
    public event Action<string, CvRect>? RoiDrawn;
    public event Action<string>? PointerInfo;
    private double scale = 1;
    private Point offset, start, panStart, panOffset;
    private Rect? draft;
    private bool dragging, panning, fitted = true;

    public ImageViewer() { ClipToBounds = true; Focusable = true; Cursor = Cursors.Hand; }
    private static void ImageChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewer = (ImageViewer)d;
        var old = e.OldValue as BitmapSource; var next = e.NewValue as BitmapSource;
        if (old == null || old.PixelWidth != next?.PixelWidth || old.PixelHeight != next?.PixelHeight) viewer.Fit();
    }
    private static void ToolChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewer = (ImageViewer)d;
        if (e.OldValue is VisionTool old) viewer.Subscribe(old, false);
        if (e.NewValue is VisionTool next) viewer.Subscribe(next, true);
        viewer.CancelDraw();
    }
    private void Subscribe(VisionTool tool, bool add)
    {
        foreach (var item in new ObservableObject[] { tool, tool.Roi, tool.SecondRoi, tool.TemplateRoi })
            if (add) item.PropertyChanged += OnToolChanged; else item.PropertyChanged -= OnToolChanged;
    }
    private void OnToolChanged(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();
    public void BeginDraw(string target) { DrawTarget = target; Cursor = Cursors.Cross; PointerInfo?.Invoke("拖动绘制 " + target + " ROI；Esc 取消"); }
    public void CancelDraw() { DrawTarget = null; draft = null; dragging = false; ReleaseMouseCapture(); Cursor = Cursors.Hand; InvalidateVisual(); }
    public void Fit()
    {
        fitted = true;
        if (Image == null || ActualWidth <= 0 || ActualHeight <= 0) return;
        scale = Math.Min(ActualWidth / Image.PixelWidth, ActualHeight / Image.PixelHeight) * .93;
        offset = new Point((ActualWidth - Image.PixelWidth * scale) / 2, (ActualHeight - Image.PixelHeight * scale) / 2);
        InvalidateVisual();
    }
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo) { base.OnRenderSizeChanged(sizeInfo); if (fitted) Fit(); }
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(15, 23, 42)), null, new Rect(RenderSize));
        if (Image == null) { Text(dc, "打开图像或连接相机开始调试", new Point(25, 25), Brushes.LightGray); return; }
        dc.DrawImage(Image, new Rect(offset.X, offset.Y, Image.PixelWidth * scale, Image.PixelHeight * scale));
        if (Tool != null)
        {
            if (Tool.Kind == ToolKind.TemplateMatch)
            {
                if (Tool.UseSearchRoi) Roi(dc, Tool.Roi, "搜索 ROI", "#FBBF24");
                if (DrawTarget == "模板") Roi(dc, Tool.TemplateRoi, "基准模板 ROI", "#C084FC");
            }
            else if (Tool.Kind == ToolKind.Line)
            { Roi(dc, Tool.Roi, "直线 1 ROI", "#FBBF24"); if (Tool.TwoLines) Roi(dc, Tool.SecondRoi, "直线 2 ROI", "#C084FC"); }
            else Roi(dc, Tool.Roi, "检测 ROI", "#FBBF24");
        }
        foreach (var overlay in Overlays ?? Array.Empty<ImageOverlay>())
        {
            if (overlay.Points.Length == 0) continue;
            var pen = new Pen((Brush)new BrushConverter().ConvertFromString(overlay.Color)!, 2);
            for (int i = 1; i < overlay.Points.Length; i++) dc.DrawLine(pen, Screen(overlay.Points[i - 1].X, overlay.Points[i - 1].Y), Screen(overlay.Points[i].X, overlay.Points[i].Y));
            if (overlay.Closed) dc.DrawLine(pen, Screen(overlay.Points[^1].X, overlay.Points[^1].Y), Screen(overlay.Points[0].X, overlay.Points[0].Y));
            if (overlay.Label.Length > 0) Text(dc, overlay.Label, Screen(overlay.Points[0].X, overlay.Points[0].Y) + new Vector(4, -20), pen.Brush);
        }
        if (draft.HasValue) dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(30, 56, 189, 248)), new Pen(Brushes.DeepSkyBlue, 2), ScreenRect(draft.Value));
        Text(dc, $"{scale * 100:F0}%", new Point(12, ActualHeight - 28), Brushes.LightSlateGray);
    }
    private void Roi(DrawingContext dc, ImageRoi roi, string label, string color)
    {
        var brush = (Brush)new BrushConverter().ConvertFromString(color)!;
        var pen = new Pen(brush, 1.5) { DashStyle = DashStyles.Dash };
        dc.DrawRectangle(null, pen, ScreenRect(new Rect(roi.X, roi.Y, Math.Max(0, roi.Width), Math.Max(0, roi.Height))));
        Text(dc, label, Screen(roi.X, roi.Y) + new Vector(0, -18), brush);
    }
    private void Text(DrawingContext dc, string text, Point position, Brush brush)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 12, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(190, 15, 23, 42)), null, new Rect(position.X - 2, position.Y - 1, formatted.Width + 4, formatted.Height + 2));
        dc.DrawText(formatted, position);
    }
    private Point Screen(double x, double y) => new(offset.X + x * scale, offset.Y + y * scale);
    private Point Pixel(Point p) => new((p.X - offset.X) / scale, (p.Y - offset.Y) / scale);
    private Point ClampedPixel(Point p) { var pixel = Pixel(p); return new Point(Math.Clamp(pixel.X, 0, Image!.PixelWidth), Math.Clamp(pixel.Y, 0, Image.PixelHeight)); }
    private Rect ScreenRect(Rect r) => new(Screen(r.X, r.Y), new Size(r.Width * scale, r.Height * scale));
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus(); if (Image == null) return;
        if (e.ClickCount == 2 && DrawTarget == null) { Fit(); return; }
        if (DrawTarget != null) { start = ClampedPixel(e.GetPosition(this)); dragging = true; }
        else { panning = true; fitted = false; panStart = e.GetPosition(this); panOffset = offset; }
        CaptureMouse(); e.Handled = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (Image == null) return;
        var p = e.GetPosition(this); var pixel = Pixel(p);
        PointerInfo?.Invoke($"X {pixel.X:F0} · Y {pixel.Y:F0} · 缩放 {scale * 100:F0}%" + (DrawTarget == null ? "" : " · 绘制 " + DrawTarget));
        if (dragging) draft = new Rect(start, ClampedPixel(p));
        if (panning) offset = panOffset + (p - panStart);
        if (dragging || panning) InvalidateVisual();
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (dragging && draft.HasValue && DrawTarget != null)
        {
            var r = draft.Value;
            int x = (int)Math.Floor(r.X), y = (int)Math.Floor(r.Y);
            int right = (int)Math.Ceiling(r.Right), bottom = (int)Math.Ceiling(r.Bottom);
            if (right > x && bottom > y) RoiDrawn?.Invoke(DrawTarget, new CvRect(x, y, right - x, bottom - y));
        }
        panning = false; CancelDraw(); e.Handled = true;
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Image == null) return;
        var p = e.GetPosition(this); var pixel = Pixel(p);
        scale = Math.Clamp(scale * (e.Delta > 0 ? 1.2 : 1 / 1.2), .02, 16);
        offset = new Point(p.X - pixel.X * scale, p.Y - pixel.Y * scale); fitted = false;
        InvalidateVisual(); e.Handled = true;
    }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.Key == Key.Escape) CancelDraw(); base.OnKeyDown(e); }
}
