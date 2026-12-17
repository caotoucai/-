using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;

namespace IndustrialVision
{
    public static class TemplateMatcher
    {
        public static DetectionResult Detect(string imagePath, VisionTemplate template, MatchOptions? options = null)
        {
            using var image = Cv2.ImRead(imagePath, ImreadModes.Grayscale);
            return Detect(image, template, options);
        }
        /// <summary>Accepts raw camera Gray8 bytes, including row padding.</summary>
        public static DetectionResult Detect(byte[] gray8, int width, int height, int stride, VisionTemplate template, MatchOptions? options = null)
        {
            if (gray8 == null || width <= 0 || height <= 0 || stride < width || gray8.LongLength < (long)stride * height)
                throw new ArgumentException("Invalid Gray8 buffer dimensions.");
            unsafe
            {
                fixed (byte* p = gray8)
                {
                    using var image = Mat.FromPixelData(height, width, MatType.CV_8UC1, (IntPtr)p, stride);
                    return Detect(image, template, options);
                }
            }
        }
        public static DetectionResult Detect(Mat image, VisionTemplate template, MatchOptions? options = null)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            var settings = options ?? new MatchOptions();
            settings.Validate();
            var watch = Stopwatch.StartNew();
            lock (template.Gate)
            {
                template.EnsureAlive();
                using var gray = Images.Gray(image);
                Rect roi = Images.Roi(gray, settings.SearchRoi);
                using var search = new Mat(gray, roi);
                using var small = new Mat();
                Cv2.Resize(search, small, new Size(), template.Scale, template.Scale, InterpolationFlags.Area);
                // Actual ratios compensate for integer rounding of the resized ROI.
                double sx = (double)small.Width / search.Width, sy = (double)small.Height / search.Height;
                double distance = settings.MinCenterDistance > 0 ? settings.MinCenterDistance : Math.Min(template.Width, template.Height) * 0.4;
                var candidateBag = new ConcurrentBag<Candidate>();
                int limitFlag = 0;
                using var scores = new Mat();
                Parallel.ForEach(template.Coarse, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) }, variant =>
                {
                    if (variant.Image.Width > small.Width || variant.Image.Height > small.Height) return;
                    using var coarseScores = new Mat();
                    // Unmasked coarse correlation is substantially faster; masked correlation is used in refinement.
                    Cv2.MatchTemplate(small, variant.Image, coarseScores, TemplateMatchModes.CCoeffNormed);
                    Sanitize(coarseScores);
                    int count = 0;
                    while (count < settings.MaxCandidates)
                    {
                        Cv2.MinMaxLoc(coarseScores, out _, out double score, out _, out Point point);
                        if (score < settings.CoarseThreshold) break;
                        candidateBag.Add(new Candidate { X = (point.X + (variant.Image.Width - 1) / 2.0) / sx,
                            Y = (point.Y + (variant.Image.Height - 1) / 2.0) / sy, Angle = variant.Angle, Score = score });
                        int rx = Math.Max(1, (int)(distance * sx)), ry = Math.Max(1, (int)(distance * sy));
                        var clear = new Rect(Math.Max(0, point.X - rx), Math.Max(0, point.Y - ry),
                            Math.Min(coarseScores.Width, point.X + rx + 1) - Math.Max(0, point.X - rx),
                            Math.Min(coarseScores.Height, point.Y + ry + 1) - Math.Max(0, point.Y - ry));
                        using var block = new Mat(coarseScores, clear);
                        block.SetTo(-1);
                        count++;
                    }
                    if (count == settings.MaxCandidates) Interlocked.Exchange(ref limitFlag, 1);
                });
                bool limited = limitFlag != 0;
                var candidates = new List<Candidate>(candidateBag);
                candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
                var selected = new List<Candidate>();
                foreach (var c in candidates)
                {
                    if (selected.Exists(p => Squared(p.X - c.X, p.Y - c.Y) < distance * distance)) continue;
                    if (selected.Count >= settings.MaxCandidates) { limited = true; break; }
                    selected.Add(c);
                }
                double coarseMs = watch.Elapsed.TotalMilliseconds;
                var matches = new List<TemplateMatch>();
                int radius = Math.Max(3, (int)Math.Ceiling(2 / template.Scale));
                foreach (var candidate in selected)
                {
                    TemplateMatch? best = null;
                    foreach (double angle in template.FineAngles(candidate.Angle))
                    {
                        var variant = template.GetFine(angle);
                        int x = (int)Math.Round(candidate.X - (variant.Image.Width - 1) / 2.0);
                        int y = (int)Math.Round(candidate.Y - (variant.Image.Height - 1) / 2.0);
                        int left = Math.Max(0, x - radius), top = Math.Max(0, y - radius);
                        int right = Math.Min(search.Width, x + variant.Image.Width + radius);
                        int bottom = Math.Min(search.Height, y + variant.Image.Height + radius);
                        if (right - left < variant.Image.Width || bottom - top < variant.Image.Height) continue;
                        FindSamplePeak(search, variant, left, top, right - variant.Image.Width, bottom - variant.Image.Height,
                            out double score, out Point point);
                        if (best != null && score <= best.Similarity) continue;
                        var center = new Point2d(roi.X + point.X + (variant.Image.Width - 1) / 2.0,
                            roi.Y + point.Y + (variant.Image.Height - 1) / 2.0);
                        best = new TemplateMatch { Center = center, Angle = angle, Similarity = score,
                            Bounds = new RotatedRect(new Point2f((float)center.X, (float)center.Y), new Size2f(template.Width, template.Height), (float)-angle) };
                    }
                    // Confirm the selected pose with full-pixel masked NCC, producing the public score.
                    if (best != null)
                    {
                        var variant = template.GetFine(best.Angle);
                        int px = (int)Math.Round(best.Center.X - roi.X - (variant.Image.Width - 1) / 2.0);
                        int py = (int)Math.Round(best.Center.Y - roi.Y - (variant.Image.Height - 1) / 2.0);
                        int left = Math.Max(0, px - 2), top = Math.Max(0, py - 2);
                        int right = Math.Min(search.Width, px + variant.Image.Width + 2), bottom = Math.Min(search.Height, py + variant.Image.Height + 2);
                        using var local = new Mat(search, new Rect(left, top, right - left, bottom - top));
                        Cv2.MatchTemplate(local, variant.Image, scores, TemplateMatchModes.CCoeffNormed, variant.Mask);
                        Sanitize(scores);
                        Cv2.MinMaxLoc(scores, out _, out double score, out _, out Point point);
                        best.Similarity = score;
                        best.Center = new Point2d(roi.X + left + point.X + (variant.Image.Width - 1) / 2.0, roi.Y + top + point.Y + (variant.Image.Height - 1) / 2.0);
                        best.Bounds = new RotatedRect(new Point2f((float)best.Center.X, (float)best.Center.Y), new Size2f(template.Width, template.Height), (float)-best.Angle);
                    }
                    if (best != null && best.Similarity >= settings.MinSimilarity) matches.Add(best);
                }
                matches.Sort((a, b) => b.Similarity.CompareTo(a.Similarity));
                var output = new List<TemplateMatch>();
                foreach (var m in matches)
                {
                    if (output.Exists(p => Squared(p.Center.X - m.Center.X, p.Center.Y - m.Center.Y) < distance * distance)) continue;
                    double radians = m.Angle * Math.PI / 180;
                    double dx = template.Settings.OutputOffsetX, dy = template.Settings.OutputOffsetY;
                    m.OutputPoint = new Point2d(m.Center.X + dx * Math.Cos(radians) + dy * Math.Sin(radians),
                        m.Center.Y - dx * Math.Sin(radians) + dy * Math.Cos(radians));
                    output.Add(m);
                    if (output.Count == settings.MaxMatches) break;
                }
                return new DetectionResult { Matches = output.AsReadOnly(), ElapsedMilliseconds = watch.Elapsed.TotalMilliseconds,
                    CoarseMilliseconds = coarseMs, RefinementMilliseconds = watch.Elapsed.TotalMilliseconds - coarseMs,
                    CandidateLimitReached = limited, MatchLimitReached = output.Count == settings.MaxMatches };
            }
        }
        private static double Squared(double x, double y) => x * x + y * y;
        private static unsafe void FindSamplePeak(Mat image, VisionTemplate.Variant v, int left, int top, int right, int bottom,
            out double score, out Point point)
        {
            long stride = image.Step();
            byte* data = (byte*)image.DataPointer;
            var offsets = new long[v.SampleX.Length];
            for (int i = 0; i < offsets.Length; i++) offsets[i] = v.SampleY[i] * stride + v.SampleX[i];
            double best = -1; int bx = left, by = top;
            double Correlation(int x, int y)
            {
                byte* p = data + y * stride + x;
                double sum = 0, squares = 0, dot = 0;
                for (int i = 0; i < offsets.Length; i++)
                {
                    double value = p[offsets[i]];
                    sum += value; squares += value * value; dot += value * v.SampleValue[i];
                }
                double energy = squares - sum * sum / offsets.Length;
                return energy > 1e-6 && v.SampleEnergy > 1e-6 ? dot / Math.Sqrt(energy * v.SampleEnergy) : -1;
            }
            for (int y = top; y <= bottom; y += 2)
                for (int x = left; x <= right; x += 2)
                { double value = Correlation(x, y); if (value > best) { best = value; bx = x; by = y; } }
            int cx = bx, cy = by;
            for (int y = Math.Max(top, cy - 1); y <= Math.Min(bottom, cy + 1); y++)
                for (int x = Math.Max(left, cx - 1); x <= Math.Min(right, cx + 1); x++)
                { double value = Correlation(x, y); if (value > best) { best = value; bx = x; by = y; } }
            score = best; point = new Point(bx, by);
        }
        private static unsafe void Sanitize(Mat scores)
        {
            for (int y = 0; y < scores.Rows; y++)
            {
                float* row = (float*)scores.Ptr(y);
                for (int x = 0; x < scores.Cols; x++)
                    if (float.IsNaN(row[x]) || float.IsInfinity(row[x]) || row[x] > 1.001f) row[x] = -1;
                    else if (row[x] > 1) row[x] = 1;
            }
        }
        private sealed class Candidate { internal double X, Y, Angle, Score; }
    }
}
