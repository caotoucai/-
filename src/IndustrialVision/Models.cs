using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace IndustrialVision
{
    public sealed class TemplateOptions
    {
        public double MinAngle { get; set; } = -180;
        public double MaxAngle { get; set; } = 180;
        public double CoarseAngleStep { get; set; } = 5;
        public double FineAngleStep { get; set; } = 1;
        public double CoarseScale { get; set; } = 0.125;
        /// <summary>Output point offset from the template pixel center at 0 degrees; X right, Y down, in pixels.</summary>
        public double OutputOffsetX { get; set; }
        public double OutputOffsetY { get; set; }
        internal TemplateOptions Copy() => (TemplateOptions)MemberwiseClone();
        internal void Validate()
        {
            if (!Finite(OutputOffsetX) || !Finite(OutputOffsetY)) throw new ArgumentException("Output point offsets must be finite.");
            if (!Finite(MinAngle) || !Finite(MaxAngle) || MinAngle < -180 || MaxAngle > 180 || MinAngle > MaxAngle)
                throw new ArgumentException("Angle range must be within [-180,180].");
            if (!Finite(CoarseAngleStep) || !Finite(FineAngleStep) || FineAngleStep <= 0 || CoarseAngleStep < FineAngleStep || CoarseAngleStep > 180)
                throw new ArgumentException("Require 0 < FineAngleStep <= CoarseAngleStep <= 180.");
            if ((MaxAngle - MinAngle) / FineAngleStep > 3600) throw new ArgumentException("Too many angle samples (maximum 3601).");
            if (!Finite(CoarseScale) || CoarseScale <= 0 || CoarseScale > 1) throw new ArgumentException("CoarseScale must be in (0,1].");
        }
        internal static bool Finite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
    }

    public sealed class MatchOptions
    {
        public Rect? SearchRoi { get; set; }
        public double MinSimilarity { get; set; } = 0.8;
        public int MaxMatches { get; set; } = 20;
        /// <summary>Coarse candidate threshold; lower values improve recall at the cost of speed.</summary>
        public double CoarseThreshold { get; set; } = 0.45;
        public int MaxCandidates { get; set; } = 80;
        /// <summary>Minimum center distance in pixels. Zero uses 40% of the smaller template dimension.</summary>
        public double MinCenterDistance { get; set; }
        internal void Validate()
        {
            if (!TemplateOptions.Finite(MinSimilarity) || MinSimilarity <= 0 || MinSimilarity > 1 ||
                !TemplateOptions.Finite(CoarseThreshold) || CoarseThreshold <= 0 || CoarseThreshold > 1 ||
                MaxMatches < 1 || MaxCandidates < MaxMatches || MaxCandidates > 10000 ||
                !TemplateOptions.Finite(MinCenterDistance) || MinCenterDistance < 0)
                throw new ArgumentException("Invalid matching options.");
        }
    }

    public sealed class TemplateMatch
    {
        public Point2d Center { get; internal set; }
        /// <summary>Selected output point in original image coordinates, transformed with the matched pose.</summary>
        public Point2d OutputPoint { get; internal set; }
        public double X => OutputPoint.X;
        public double Y => OutputPoint.Y;
        /// <summary>Normalized grayscale correlation in [0,1]; not a probability.</summary>
        public double Similarity { get; internal set; }
        /// <summary>Degrees, positive counterclockwise as seen in the image.</summary>
        public double Angle { get; internal set; }
        public RotatedRect Bounds { get; internal set; }
    }

    public sealed class DetectionResult
    {
        public IReadOnlyList<TemplateMatch> Matches { get; internal set; } = Array.Empty<TemplateMatch>();
        public int Count => Matches.Count;
        public double ElapsedMilliseconds { get; internal set; }
        public double CoarseMilliseconds { get; internal set; }
        public double RefinementMilliseconds { get; internal set; }
        /// <summary>True when coarse candidates hit the configured cap; more objects may be present.</summary>
        public bool CandidateLimitReached { get; internal set; }
        /// <summary>True if the reported count reaches MaxMatches; count may be capped.</summary>
        public bool MatchLimitReached { get; internal set; }
    }

    public sealed class LineOptions
    {
        public double CannyLow { get; set; } = 50;
        public double CannyHigh { get; set; } = 150;
        public int HoughThreshold { get; set; } = 30;
        public double MinLength { get; set; } = 30;
        public double MaxGap { get; set; } = 10;
        public double FitDistance { get; set; } = 2;
        /// <summary>Undirected line angle, in degrees. Image Y increases downwards.</summary>
        public double? ExpectedAngle { get; set; }
        public double AngleTolerance { get; set; } = 15;
        internal void Validate()
        {
            if (!TemplateOptions.Finite(CannyLow) || !TemplateOptions.Finite(CannyHigh) || CannyLow < 0 || CannyHigh <= CannyLow ||
                HoughThreshold < 1 || !TemplateOptions.Finite(MinLength) || MinLength <= 0 ||
                !TemplateOptions.Finite(MaxGap) || MaxGap < 0 || !TemplateOptions.Finite(FitDistance) || FitDistance <= 0 ||
                !TemplateOptions.Finite(AngleTolerance) || AngleTolerance < 0 || AngleTolerance > 90 ||
                (ExpectedAngle.HasValue && !TemplateOptions.Finite(ExpectedAngle.Value))) throw new ArgumentException("Invalid line options.");
        }
    }

    public sealed class DetectedLine
    {
        public Point2d Start { get; internal set; }
        public Point2d End { get; internal set; }
        public double Angle { get; internal set; }
        public double Length { get; internal set; }
        public int SupportPoints { get; internal set; }
        public double RmsError { get; internal set; }
    }

    public enum IntersectionStatus { Success, FirstLineNotFound, SecondLineNotFound, Parallel }
    public sealed class IntersectionResult
    {
        public IntersectionStatus Status { get; internal set; }
        public DetectedLine? First { get; internal set; }
        public DetectedLine? Second { get; internal set; }
        public Point2d? Point { get; internal set; }
    }

    internal static class Images
    {
        internal static Mat Gray(Mat image)
        {
            if (image == null || image.Empty() || image.Depth() != MatType.CV_8U) throw new ArgumentException("Expected nonempty 8-bit image.");
            if (image.Channels() == 1) return new Mat(image, new Rect(0, 0, image.Width, image.Height));
            var gray = new Mat();
            if (image.Channels() == 3) Cv2.CvtColor(image, gray, ColorConversionCodes.BGR2GRAY);
            else if (image.Channels() == 4) Cv2.CvtColor(image, gray, ColorConversionCodes.BGRA2GRAY);
            else { gray.Dispose(); throw new ArgumentException("Supported channels: Gray8, BGR24, BGRA32."); }
            return gray;
        }
        internal static Rect Roi(Mat image, Rect? roi)
        {
            var r = roi ?? new Rect(0, 0, image.Width, image.Height);
            if (r.X < 0 || r.Y < 0 || r.Width <= 0 || r.Height <= 0 || (long)r.X + r.Width > image.Width || (long)r.Y + r.Height > image.Height)
                throw new ArgumentOutOfRangeException(nameof(roi), "ROI must lie entirely inside the image.");
            return r;
        }
    }
}
