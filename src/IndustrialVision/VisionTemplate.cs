using System;
using System.Collections.Generic;
using System.IO;
using OpenCvSharp;

namespace IndustrialVision
{
    /// <summary>Reusable template with cached angle variants. Dispose when no longer needed.</summary>
    public sealed class VisionTemplate : IDisposable
    {
        internal readonly object Gate = new object();
        internal readonly Mat Original;
        internal readonly List<Variant> Coarse = new List<Variant>();
        internal readonly Dictionary<double, Variant> Fine = new Dictionary<double, Variant>();
        internal readonly TemplateOptions Settings;
        internal readonly double Scale;
        private bool disposed;
        public int Width => Original.Width;
        public int Height => Original.Height;
        public TemplateOptions Options => Settings.Copy();

        private VisionTemplate(Mat original, TemplateOptions settings)
        {
            Original = original;
            Settings = settings.Copy();
            Scale = Math.Min(1, Math.Max(settings.CoarseScale, 16.0 / Math.Min(original.Width, original.Height)));
            try
            {
                using var small = new Mat();
                Cv2.Resize(original, small, new Size(), Scale, Scale, InterpolationFlags.Area);
                foreach (double angle in Angles(settings.MinAngle, settings.MaxAngle, settings.CoarseAngleStep))
                    Coarse.Add(Variant.Create(small, angle));
            }
            catch { Dispose(); throw; }
        }
        public static VisionTemplate Create(Mat image, Rect roi, TemplateOptions? options = null)
        {
            var settings = options ?? new TemplateOptions();
            settings.Validate();
            using var gray = Images.Gray(image);
            Images.Roi(gray, roi);
            if (roi.Width < 16 || roi.Height < 16) throw new ArgumentException("Template must be at least 16 x 16 pixels.");
            using var crop = new Mat(gray, roi);
            Cv2.MeanStdDev(crop, out _, out Scalar stddev);
            if (stddev.Val0 < 2) throw new ArgumentException("Template has insufficient grayscale contrast.");
            return new VisionTemplate(crop.Clone(), settings);
        }
        public static VisionTemplate Create(string imagePath, Rect roi, TemplateOptions? options = null)
        {
            using var image = Cv2.ImRead(imagePath, ImreadModes.Grayscale);
            return Create(image, roi, options);
        }
        public void Save(string path)
        {
            lock (Gate)
            {
                EnsureAlive();
                using var stream = File.Create(path);
                using var writer = new BinaryWriter(stream);
                writer.Write("IndustrialVision.Template.2");
                writer.Write(Settings.MinAngle); writer.Write(Settings.MaxAngle);
                writer.Write(Settings.CoarseAngleStep); writer.Write(Settings.FineAngleStep); writer.Write(Settings.CoarseScale);
                writer.Write(Settings.OutputOffsetX); writer.Write(Settings.OutputOffsetY);
                byte[] png = Original.ImEncode(".png");
                writer.Write(png.Length); writer.Write(png);
            }
        }
        public static VisionTemplate Load(string path)
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            string format = reader.ReadString();
            if (format != "IndustrialVision.Template.1" && format != "IndustrialVision.Template.2") throw new InvalidDataException("Unknown template format.");
            var settings = new TemplateOptions { MinAngle = reader.ReadDouble(), MaxAngle = reader.ReadDouble(),
                CoarseAngleStep = reader.ReadDouble(), FineAngleStep = reader.ReadDouble(), CoarseScale = reader.ReadDouble() };
            if (format == "IndustrialVision.Template.2") { settings.OutputOffsetX = reader.ReadDouble(); settings.OutputOffsetY = reader.ReadDouble(); }
            int length = reader.ReadInt32();
            if (length <= 0 || length > 100_000_000) throw new InvalidDataException("Invalid template image size.");
            byte[] bytes = reader.ReadBytes(length);
            if (bytes.Length != length) throw new EndOfStreamException();
            using var image = Cv2.ImDecode(bytes, ImreadModes.Grayscale);
            return Create(image, new Rect(0, 0, image.Width, image.Height), settings);
        }
        internal Variant GetFine(double angle)
        {
            angle = Math.Round(angle, 6);
            if (!Fine.TryGetValue(angle, out var value)) { value = Variant.Create(Original, angle); Fine.Add(angle, value); }
            return value;
        }
        /// <summary>Precompute full-resolution rotations to remove first-frame cache cost.</summary>
        public void WarmUp()
        {
            lock (Gate) { EnsureAlive(); foreach (var coarse in Coarse)
                foreach (double a in FineAngles(coarse.Angle)) GetFine(a); }
        }
        internal IEnumerable<double> FineAngles(double angle)
        {
            bool fullCircle = Settings.MinAngle == -180 && Settings.MaxAngle == 180;
            foreach (double a in Angles(fullCircle ? angle - Settings.CoarseAngleStep : Math.Max(Settings.MinAngle, angle - Settings.CoarseAngleStep),
                fullCircle ? angle + Settings.CoarseAngleStep : Math.Min(Settings.MaxAngle, angle + Settings.CoarseAngleStep), Settings.FineAngleStep))
                yield return fullCircle ? ((a + 180) % 360 + 360) % 360 - 180 : a;
        }
        internal static IEnumerable<double> Angles(double min, double max, double step)
        {
            int count = (int)Math.Floor((max - min) / step + 1e-8);
            for (int i = 0; i <= count; i++) yield return Math.Round(min + i * step, 6);
            if (min + count * step < max - 1e-6) yield return max;
        }
        internal void EnsureAlive() { if (disposed) throw new ObjectDisposedException(nameof(VisionTemplate)); }
        public void Dispose()
        {
            lock (Gate)
            {
                if (disposed) return;
                disposed = true;
                foreach (var v in Coarse) v.Dispose();
                foreach (var v in Fine.Values) v.Dispose();
                Original.Dispose();
            }
        }

        internal sealed class Variant : IDisposable
        {
            internal Mat Image = new Mat();
            internal Mat Mask = new Mat();
            internal double Angle;
            internal int[] SampleX = Array.Empty<int>(), SampleY = Array.Empty<int>();
            internal double[] SampleValue = Array.Empty<double>();
            internal double SampleEnergy;
            internal static Variant Create(Mat source, double angle)
            {
                var v = new Variant { Angle = angle };
                try
                {
                    double rad = angle * Math.PI / 180;
                    int w = (int)Math.Ceiling(Math.Abs(source.Width * Math.Cos(rad)) + Math.Abs(source.Height * Math.Sin(rad)) - 1e-8);
                    int h = (int)Math.Ceiling(Math.Abs(source.Width * Math.Sin(rad)) + Math.Abs(source.Height * Math.Cos(rad)) - 1e-8);
                    using var rotation = Cv2.GetRotationMatrix2D(new Point2f((source.Width - 1) / 2f, (source.Height - 1) / 2f), angle, 1);
                    rotation.Set(0, 2, rotation.At<double>(0, 2) + (w - source.Width) / 2.0);
                    rotation.Set(1, 2, rotation.At<double>(1, 2) + (h - source.Height) / 2.0);
                    Cv2.WarpAffine(source, v.Image, rotation, new Size(w, h), InterpolationFlags.Linear, BorderTypes.Constant, Cv2.Mean(source));
                    using var mask = new Mat(source.Size(), MatType.CV_8UC1, Scalar.White);
                    Cv2.WarpAffine(mask, v.Mask, rotation, new Size(w, h), InterpolationFlags.Nearest, BorderTypes.Constant, Scalar.Black);
                    var xs = new List<int>(); var ys = new List<int>(); var values = new List<double>();
                    int sampleStep = Math.Max(1, (int)Math.Sqrt(source.Width * source.Height / 512.0));
                    for (int y = sampleStep / 2; y < h; y += sampleStep)
                        for (int x = sampleStep / 2; x < w; x += sampleStep)
                            if (v.Mask.At<byte>(y, x) != 0) { xs.Add(x); ys.Add(y); values.Add(v.Image.At<byte>(y, x)); }
                    double mean = 0; foreach (double value in values) mean += value; mean /= values.Count;
                    for (int i = 0; i < values.Count; i++) { values[i] -= mean; v.SampleEnergy += values[i] * values[i]; }
                    v.SampleX = xs.ToArray(); v.SampleY = ys.ToArray(); v.SampleValue = values.ToArray();
                    return v;
                }
                catch { v.Dispose(); throw; }
            }
            public void Dispose() { Image.Dispose(); Mask.Dispose(); }
        }
    }
}
