using IndustrialVision;
using OpenCvSharp;

if (args.Length == 0)
{
    Console.WriteLine("create <image> <model.ivt> <x> <y> <width> <height> [minAngle=-180] [maxAngle=180] [outputOffsetX=0] [outputOffsetY=0]");
    Console.WriteLine("match <image> <model.ivt> [minSimilarity=0.8] [maxMatches=20]");
    Console.WriteLine("line <image> <x> <y> <width> <height>");
    Console.WriteLine("cross <image> <x1> <y1> <w1> <h1> <x2> <y2> <w2> <h2>");
    return;
}
int Int(int index) => int.Parse(args[index], System.Globalization.CultureInfo.InvariantCulture);
double Num(int index) => double.Parse(args[index], System.Globalization.CultureInfo.InvariantCulture);
Rect Roi(int index) => new Rect(Int(index), Int(index + 1), Int(index + 2), Int(index + 3));
Cv2.SetNumThreads(1); // Application-wide OpenCV setting; benchmark for your CPU.
try
{
    switch (args[0].ToLowerInvariant())
    {
        case "create":
            using (var template = VisionTemplate.Create(args[1], Roi(3), new TemplateOptions { MinAngle = args.Length > 7 ? Num(7) : -180, MaxAngle = args.Length > 8 ? Num(8) : 180,
                OutputOffsetX = args.Length > 9 ? Num(9) : 0, OutputOffsetY = args.Length > 10 ? Num(10) : 0 }))
            { template.Save(args[2]); Console.WriteLine($"Saved {template.Width}x{template.Height} template: {args[2]}"); }
            break;
        case "match":
            using (var template = VisionTemplate.Load(args[2]))
            using (var image = Cv2.ImRead(args[1], ImreadModes.Grayscale))
            {
                template.WarmUp();
                var result = TemplateMatcher.Detect(image, template, new MatchOptions { MinSimilarity = args.Length > 3 ? Num(3) : .8, MaxMatches = args.Length > 4 ? Int(4) : 20, MaxCandidates = args.Length > 4 ? Math.Max(80, Int(4) * 4) : 80 });
                Console.WriteLine($"Count={result.Count}, time={result.ElapsedMilliseconds:F2} ms, candidateLimit={result.CandidateLimitReached}, matchLimit={result.MatchLimitReached}");
                foreach (var m in result.Matches) Console.WriteLine($"X={m.X:F2}, Y={m.Y:F2}, ANGLE={m.Angle:F1}, score={m.Similarity:F4}");
            }
            break;
        case "line":
            var line = LineDetector.FindLine(args[1], Roi(2));
            Console.WriteLine(line == null ? "No line found" : $"({line.Start.X:F2},{line.Start.Y:F2}) -> ({line.End.X:F2},{line.End.Y:F2}), angle={line.Angle:F2}, RMS={line.RmsError:F3}");
            break;
        case "cross":
            using (var image = Cv2.ImRead(args[1], ImreadModes.Grayscale))
            {
                var result = LineDetector.FindIntersection(image, Roi(2), Roi(6));
                Console.WriteLine($"{result.Status}: {result.Point}");
            }
            break;
        default: throw new ArgumentException("Unknown command");
    }
}
catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
