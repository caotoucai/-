using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace IndustrialVision
{
    public static class LineDetector
    {
        public static DetectedLine? FindLine(string imagePath, Rect roi, LineOptions? options = null)
        {
            using var image = Cv2.ImRead(imagePath, ImreadModes.Grayscale);
            return FindLine(image, roi, options);
        }
        /// <summary>Find the strongest line in an ROI, optionally constrained by orientation.</summary>
        public static DetectedLine? FindLine(Mat image, Rect roi, LineOptions? options = null)
        {
            var settings = options ?? new LineOptions();
            settings.Validate();
            using var gray = Images.Gray(image);
            Images.Roi(gray, roi);
            using var crop = new Mat(gray, roi);
            using var edges = new Mat();
            Cv2.Canny(crop, edges, settings.CannyLow, settings.CannyHigh);
            var segments = Cv2.HoughLinesP(edges, 1, Math.PI / 180, settings.HoughThreshold, settings.MinLength, settings.MaxGap);
            LineSegmentPoint? longest = null;
            double length = 0;
            foreach (var segment in segments)
            {
                double dx = segment.P2.X - segment.P1.X, dy = segment.P2.Y - segment.P1.Y;
                double angle = Math.Atan2(dy, dx) * 180 / Math.PI;
                if (settings.ExpectedAngle.HasValue && AngleDistance(angle, settings.ExpectedAngle.Value) > settings.AngleTolerance) continue;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len > length) { longest = segment; length = len; }
            }
            if (!longest.HasValue) return null;
            var s = longest.Value;
            double vx = (s.P2.X - s.P1.X) / length, vy = (s.P2.Y - s.P1.Y) / length;
            var points = new List<Point2f>();
            // Restrict fitting to support near the selected segment, avoiding distant collinear clutter.
            unsafe
            {
                for (int y = 0; y < edges.Height; y++)
                {
                    byte* row = (byte*)edges.Ptr(y);
                    for (int x = 0; x < edges.Width; x++)
                    {
                        if (row[x] == 0) continue;
                        double dx = x - s.P1.X, dy = y - s.P1.Y;
                        double projection = dx * vx + dy * vy;
                        if (projection >= -settings.MaxGap && projection <= length + settings.MaxGap && Math.Abs(dx * vy - dy * vx) <= settings.FitDistance)
                            points.Add(new Point2f(x, y));
                    }
                }
            }
            if (points.Count < 2) return null;
            Line2D fit = Cv2.FitLine(points, DistanceTypes.L2, 0, 0.01, 0.01);
            double min = double.PositiveInfinity, max = double.NegativeInfinity, sum = 0;
            foreach (var p in points)
            {
                double dx = p.X - fit.X1, dy = p.Y - fit.Y1;
                double projection = dx * fit.Vx + dy * fit.Vy;
                min = Math.Min(min, projection); max = Math.Max(max, projection);
                double error = dx * fit.Vy - dy * fit.Vx; sum += error * error;
            }
            double fittedAngle = Math.Atan2(fit.Vy, fit.Vx) * 180 / Math.PI;
            if (settings.ExpectedAngle.HasValue && AngleDistance(fittedAngle, settings.ExpectedAngle.Value) > settings.AngleTolerance) return null;
            return new DetectedLine {
                Start = new Point2d(roi.X + fit.X1 + min * fit.Vx, roi.Y + fit.Y1 + min * fit.Vy),
                End = new Point2d(roi.X + fit.X1 + max * fit.Vx, roi.Y + fit.Y1 + max * fit.Vy),
                Angle = (fittedAngle + 180) % 180, Length = max - min,
                SupportPoints = points.Count, RmsError = Math.Sqrt(sum / points.Count) };
        }
        /// <summary>Intersection of the infinite extensions of two independently detected ROI lines.</summary>
        public static IntersectionResult FindIntersection(Mat image, Rect firstRoi, Rect secondRoi,
            LineOptions? firstOptions = null, LineOptions? secondOptions = null, double minCrossAngle = 2)
        {
            if (!TemplateOptions.Finite(minCrossAngle) || minCrossAngle <= 0 || minCrossAngle > 90) throw new ArgumentOutOfRangeException(nameof(minCrossAngle));
            var a = FindLine(image, firstRoi, firstOptions);
            var b = FindLine(image, secondRoi, secondOptions);
            var result = new IntersectionResult { First = a, Second = b };
            if (a == null) { result.Status = IntersectionStatus.FirstLineNotFound; return result; }
            if (b == null) { result.Status = IntersectionStatus.SecondLineNotFound; return result; }
            if (AngleDistance(a.Angle, b.Angle) < minCrossAngle) { result.Status = IntersectionStatus.Parallel; return result; }
            double ax = a.End.X - a.Start.X, ay = a.End.Y - a.Start.Y;
            double bx = b.End.X - b.Start.X, by = b.End.Y - b.Start.Y;
            double t = ((b.Start.X - a.Start.X) * by - (b.Start.Y - a.Start.Y) * bx) / (ax * by - ay * bx);
            result.Point = new Point2d(a.Start.X + t * ax, a.Start.Y + t * ay);
            result.Status = IntersectionStatus.Success;
            return result;
        }
        private static double AngleDistance(double a, double b)
        {
            double diff = Math.Abs(a - b) % 180;
            return Math.Min(diff, 180 - diff);
        }
    }
}
