using System.Diagnostics;
using System.Text.Json;
using IndustrialVision;
using OpenCvSharp;

string output = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.GetFullPath("artifacts/smoke");
Directory.CreateDirectory(output);
Cv2.SetNumThreads(Math.Min(4, Environment.ProcessorCount));
int passed = 0;
void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL: " + name); passed++; Console.WriteLine("PASS: " + name); }
double Distance(Point2d a, Point2d b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
double AngleError(double a, double b) { double d = Math.Abs(a - b) % 360; return Math.Min(d, 360 - d); }

using var pattern = new Mat(128, 160, MatType.CV_8UC1, new Scalar(40));
Cv2.Rectangle(pattern, new Rect(12, 15, 110, 80), new Scalar(220), -1);
Cv2.Circle(pattern, new Point(45, 42), 17, new Scalar(70), -1);
Cv2.Rectangle(pattern, new Rect(88, 24, 18, 40), new Scalar(100), -1);
Cv2.Line(pattern, new Point(25, 108), new Point(145, 76), new Scalar(170), 5);
Cv2.Circle(pattern, new Point(136, 22), 8, new Scalar(250), -1);
Cv2.ImWrite(Path.Combine(output, "template.png"), pattern);
using var template = VisionTemplate.Create(pattern, new Rect(0, 0, pattern.Width, pattern.Height));
template.Save(Path.Combine(output, "part.ivt"));
using var loaded = VisionTemplate.Load(Path.Combine(output, "part.ivt"));
Check(loaded.Width == 160 && loaded.Options.MinAngle == -180, "template persistence");

void Stamp(Mat frame, Point center, double angle)
{
    using var transform = Cv2.GetRotationMatrix2D(new Point2f((pattern.Width - 1) / 2f, (pattern.Height - 1) / 2f), angle, 1);
    transform.Set(0, 2, transform.At<double>(0, 2) + center.X - (pattern.Width - 1) / 2.0);
    transform.Set(1, 2, transform.At<double>(1, 2) + center.Y - (pattern.Height - 1) / 2.0);
    using var warped = new Mat();
    using var mask = new Mat();
    using var sourceMask = new Mat(pattern.Size(), MatType.CV_8UC1, Scalar.White);
    Cv2.WarpAffine(pattern, warped, transform, frame.Size(), InterpolationFlags.Linear, BorderTypes.Constant, new Scalar(40));
    Cv2.WarpAffine(sourceMask, mask, transform, frame.Size(), InterpolationFlags.Nearest);
    warped.CopyTo(frame, mask);
}

using var frame = new Mat(2048, 2448, MatType.CV_8UC1, new Scalar(40));
var targets = new[] { (new Point(350, 400), -137.0), (new Point(1150, 1100), 23.0), (new Point(2010, 1550), 178.0) };
foreach (var (center, angle) in targets) Stamp(frame, center, angle);
Cv2.ImWrite(Path.Combine(output, "incoming-5mp.png"), frame);
var options = new MatchOptions { MaxMatches = 10, MaxCandidates = 40, MinSimilarity = 0.8 };
template.WarmUp();
var result = TemplateMatcher.Detect(frame, template, options);
Console.WriteLine(JsonSerializer.Serialize(result));
Check(result.Count == targets.Length, "5 MP multi-instance count");
foreach (var (center, angle) in targets)
{
    var match = result.Matches.OrderBy(m => Distance(m.Center, new Point2d(center.X, center.Y))).First();
    Check(Distance(match.Center, new Point2d(center.X, center.Y)) < 3 && AngleError(match.Angle, angle) <= 1.1 && match.Similarity > 0.9, $"position, score, angle {angle}");
}
var roiResult = TemplateMatcher.Detect(frame, loaded, new MatchOptions { SearchRoi = new Rect(950, 900, 400, 400), MaxMatches = 2, MaxCandidates = 10 });
Check(roiResult.Count == 1 && Distance(roiResult.Matches[0].Center, new Point2d(1150, 1100)) < 3, "ROI global coordinates");
using var blank = new Mat(512, 512, MatType.CV_8UC1, new Scalar(40));
Check(TemplateMatcher.Detect(blank, template, options).Count == 0, "constant frame has no false matches");
using var changed = new Mat();
frame.ConvertTo(changed, MatType.CV_8UC1, 0.75, 30);
using var noise = new Mat(frame.Size(), MatType.CV_8SC1);
Cv2.Randn(noise, 0, 3);
Cv2.Add(changed, noise, changed, dtype: MatType.CV_8UC1.Value);
var noisyResult = TemplateMatcher.Detect(changed, template, options);
Check(noisyResult.Count == 3 && noisyResult.Matches.All(m => m.Similarity > 0.9), "brightness change and sensor noise");
using var cardinal = new Mat(800, 1200, MatType.CV_8UC1, new Scalar(40));
var cardinalTargets = new[] { (new Point(160, 160), 0.0), (new Point(500, 200), 90.0), (new Point(850, 250), -90.0), (new Point(600, 600), 180.0) };
foreach (var (center, angle) in cardinalTargets) Stamp(cardinal, center, angle);
var cardinalResult = TemplateMatcher.Detect(cardinal, template, options);
Check(cardinalResult.Count == 4 && cardinalTargets.All(t => cardinalResult.Matches.Any(m => Distance(m.Center, new Point2d(t.Item1.X, t.Item1.Y)) < 3 && AngleError(m.Angle, t.Item2) <= 1)), "0, +/-90, and 180 degree rotations");
Check(cardinalResult.Matches.All(m => Distance(m.OutputPoint, m.Center) < 1e-9), "default output point preserves template center");
using var offsetTemplate = VisionTemplate.Create(pattern, new Rect(0, 0, 160, 128), new TemplateOptions { OutputOffsetX = 31.5, OutputOffsetY = -17.5 });
offsetTemplate.Save(Path.Combine(output, "offset.ivt"));
using var offsetLoaded = VisionTemplate.Load(Path.Combine(output, "offset.ivt"));
Check(offsetLoaded.Options.OutputOffsetX == 31.5 && offsetLoaded.Options.OutputOffsetY == -17.5, "custom output point template persistence");
void CheckOutputPoints(Mat image, (Point, double)[] poses, string name)
{
    var detected = TemplateMatcher.Detect(image, offsetLoaded, options);
    Check(detected.Count == poses.Length && poses.All(t => {
        var m = detected.Matches.OrderBy(m => Distance(m.Center, new Point2d(t.Item1.X, t.Item1.Y))).First();
        using var transform = Cv2.GetRotationMatrix2D(new Point2f(79.5f, 63.5f), t.Item2, 1);
        double x = transform.At<double>(0, 0) * 111 + transform.At<double>(0, 1) * 46 + transform.At<double>(0, 2) + t.Item1.X - 79.5;
        double y = transform.At<double>(1, 0) * 111 + transform.At<double>(1, 1) * 46 + transform.At<double>(1, 2) + t.Item1.Y - 63.5;
        return Distance(m.OutputPoint, new Point2d(x, y)) < 3 && m.X == m.OutputPoint.X && m.Y == m.OutputPoint.Y;
    }), name);
}
CheckOutputPoints(cardinal, cardinalTargets, "selected point follows 0, +/-90 and 180 degree poses");
CheckOutputPoints(frame, targets, "selected point follows arbitrary rotations");
var offsetRoi = TemplateMatcher.Detect(frame, offsetLoaded, new MatchOptions { SearchRoi = new Rect(950, 900, 400, 400), MaxMatches = 2, MaxCandidates = 10 });
Check(offsetRoi.Count == 1 && Distance(offsetRoi.Matches[0].OutputPoint, new Point2d(1150 + 31.5 * Math.Cos(23 * Math.PI / 180) - 17.5 * Math.Sin(23 * Math.PI / 180), 1100 - 31.5 * Math.Sin(23 * Math.PI / 180) - 17.5 * Math.Cos(23 * Math.PI / 180))) < 3, "output point uses global ROI coordinates");
string legacyPath = Path.Combine(output, "legacy.ivt");
using (var writer = new BinaryWriter(File.Create(legacyPath)))
{
    writer.Write("IndustrialVision.Template.1"); writer.Write(-180d); writer.Write(180d); writer.Write(5d); writer.Write(1d); writer.Write(.125d);
    byte[] png = pattern.ImEncode(".png"); writer.Write(png.Length); writer.Write(png);
}
using var legacyLoaded = VisionTemplate.Load(legacyPath);
Check(legacyLoaded.Options.OutputOffsetX == 0 && legacyLoaded.Options.OutputOffsetY == 0, "version 1 templates remain readable");
bool invalidOutputRejected = false;
try { using var invalidOutput = VisionTemplate.Create(pattern, new Rect(0, 0, 160, 128), new TemplateOptions { OutputOffsetX = double.NaN }); }
catch (ArgumentException) { invalidOutputRejected = true; }
Check(invalidOutputRejected, "nonfinite output point rejected");
bool rejected = false;
try { using var invalid = VisionTemplate.Create(blank, new Rect(0, 0, 64, 64)); } catch (ArgumentException) { rejected = true; }
Check(rejected, "constant template rejected");
using var straightTemplate = VisionTemplate.Create(pattern, new Rect(0, 0, 160, 128), new TemplateOptions { MinAngle = 0, MaxAngle = 0 });
using var straight = new Mat(320, 400, MatType.CV_8UC1, new Scalar(40));
Stamp(straight, new Point(200, 160), 0);
byte[] buffer = new byte[408 * 320];
for (int y = 0; y < straight.Rows; y++) System.Runtime.InteropServices.Marshal.Copy(straight.Ptr(y), buffer, y * 408, straight.Cols);
Check(TemplateMatcher.Detect(buffer, 400, 320, 408, straightTemplate).Count == 1, "camera buffer with padded stride");

using var lines = new Mat(600, 800, MatType.CV_8UC1, Scalar.Black);
Cv2.Line(lines, new Point(100, 200), new Point(700, 200), Scalar.White, 1);
Cv2.Line(lines, new Point(450, 80), new Point(450, 520), Scalar.White, 1);
var horizontal = new Rect(100, 170, 300, 60);
var vertical = new Rect(420, 250, 60, 250);
var line = LineDetector.FindLine(lines, horizontal, new LineOptions { ExpectedAngle = 0 });
Check(line != null && line.Length > 250 && Math.Abs(line.Start.Y - 200) < 2, "ROI line fitting");
var intersection = LineDetector.FindIntersection(lines, horizontal, vertical, new LineOptions { ExpectedAngle = 0 }, new LineOptions { ExpectedAngle = 90 });
Check(intersection.Status == IntersectionStatus.Success && Distance(intersection.Point!.Value, new Point2d(450, 200)) < 3, "two ROI line intersection");
Check(LineDetector.FindIntersection(lines, horizontal, horizontal).Status == IntersectionStatus.Parallel, "parallel lines reported");
Check(LineDetector.FindLine(blank, new Rect(0, 0, 512, 512)) == null, "no line in blank ROI");
Check(LineDetector.FindIntersection(lines, new Rect(0, 0, 50, 50), vertical).Status == IntersectionStatus.FirstLineNotFound, "missing first line reported");
Check(LineDetector.FindIntersection(lines, horizontal, new Rect(0, 0, 50, 50)).Status == IntersectionStatus.SecondLineNotFound, "missing second line reported");
using var diagonal = new Mat(400, 400, MatType.CV_8UC1, Scalar.Black);
Cv2.Line(diagonal, new Point(40, 50), new Point(350, 320), Scalar.White, 1);
var dl = LineDetector.FindLine(diagonal, new Rect(0, 0, 400, 400), new LineOptions { ExpectedAngle = 41, AngleTolerance = 5 });
Check(dl != null && Math.Abs(dl.Angle - 41.06) < 1 && dl.RmsError < 1.5, "diagonal line and residual");
var times = new List<double>();
for (int i = 0; i < 25; i++) { var r = TemplateMatcher.Detect(frame, template, options); times.Add(r.ElapsedMilliseconds); }
times.Sort();
var lineTimes = new List<double>();
for (int i = 0; i < 25; i++) { var w = Stopwatch.StartNew(); LineDetector.FindIntersection(lines, horizontal, vertical); lineTimes.Add(w.Elapsed.TotalMilliseconds); }
lineTimes.Sort();
var report = new { Date = DateTimeOffset.Now, Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
    Cpu = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"), OpenCvThreads = Cv2.GetNumThreads(), Image = "2448x2048 Gray8", Template = "160x128", Instances = 3,
    MinAngle = -180, MaxAngle = 180, CoarseStep = 5, FineStep = 1, CoarseScale = template.Options.CoarseScale,
    Samples = times.Count, MatchMedianMs = times[times.Count / 2], MatchP95Ms = times[(int)Math.Ceiling(times.Count * .95) - 1],
    TwoLineMedianMs = lineTimes[lineTimes.Count / 2], Passed = passed, Scope = "Synthetic images, preloaded frames, warmed template; excludes acquisition and disk decoding." };
File.WriteAllText(Path.Combine(output, "benchmark.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
