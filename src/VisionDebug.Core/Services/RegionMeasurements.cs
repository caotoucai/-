using OpenCvSharp;
using VisionDebug.Core.Models;

namespace VisionDebug.Core.Services;

internal static class RegionMeasurements
{
    internal const int DisplayedBlobLimit = 100;
    internal sealed record Blob(int Label, Rect Bounds, Point2d Center, int Area);
    internal sealed record BlobResult(int Count, long TotalArea, Blob[] Displayed);

    internal static (double Mean, double Deviation, double Minimum, double Maximum) Gray(Mat image, Rect roi)
    {
        using var gray = CropGray(image, roi);
        Cv2.MeanStdDev(gray, out Scalar mean, out Scalar deviation);
        Cv2.MinMaxLoc(gray, out double min, out double max);
        return (mean.Val0, deviation.Val0, min, max);
    }

    internal static BlobResult Blobs(Mat image, Rect roi, BlobSettings settings, CancellationToken cancellationToken)
    {
        using var gray = CropGray(image, roi);
        using var mask = new Mat();
        using var labels = new Mat();
        using var stats = new Mat();
        using var centers = new Mat();
        Cv2.Threshold(gray, mask, settings.Threshold, 255, settings.Polarity == BlobPolarity.Bright ? ThresholdTypes.Binary : ThresholdTypes.BinaryInv);
        int size = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centers, PixelConnectivity.Connectivity8);

        int count = 0;
        long totalArea = 0;
        var largest = new PriorityQueue<Blob, (int Area, int Tie)>(DisplayedBlobLimit);
        for (int label = 1; label < size; label++) // 0 is the background
        {
            if ((label & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            int area = stats.At<int>(label, (int)ConnectedComponentsTypes.Area);
            if (area < settings.MinArea || (settings.MaxArea > 0 && area > settings.MaxArea)) continue;
            count++;
            totalArea += area;
            if (largest.Count == DisplayedBlobLimit && largest.TryPeek(out _, out var smallest) && area <= smallest.Area) continue;
            var rect = new Rect(roi.X + stats.At<int>(label, (int)ConnectedComponentsTypes.Left),
                roi.Y + stats.At<int>(label, (int)ConnectedComponentsTypes.Top),
                stats.At<int>(label, (int)ConnectedComponentsTypes.Width), stats.At<int>(label, (int)ConnectedComponentsTypes.Height));
            var center = new Point2d(roi.X + centers.At<double>(label, 0), roi.Y + centers.At<double>(label, 1));
            var blob = new Blob(label, rect, center, area);
            if (largest.Count == DisplayedBlobLimit) largest.EnqueueDequeue(blob, (area, -label));
            else largest.Enqueue(blob, (area, -label));
        }
        var displayed = largest.UnorderedItems.Select(item => item.Element).OrderByDescending(b => b.Area).ThenBy(b => b.Label).ToArray();
        return new BlobResult(count, totalArea, displayed);
    }

    private static Mat CropGray(Mat image, Rect roi)
    {
        if (image.Empty() || image.Depth() != MatType.CV_8U || image.Channels() is not (1 or 3 or 4))
            throw new ArgumentException("需要 8 位灰度或彩色图像。");
        if (roi.X < 0 || roi.Y < 0 || roi.Width <= 0 || roi.Height <= 0 ||
            roi.X > image.Width - roi.Width || roi.Y > image.Height - roi.Height)
            throw new ArgumentException("ROI 超出图像范围，请重新框选。");
        var crop = new Mat(image, roi);
        if (image.Channels() == 1) return crop;
        using (crop)
        {
            var gray = new Mat();
            try { Cv2.CvtColor(crop, gray, image.Channels() == 3 ? ColorConversionCodes.BGR2GRAY : ColorConversionCodes.BGRA2GRAY); return gray; }
            catch { gray.Dispose(); throw; }
        }
    }
}
