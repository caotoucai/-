using OpenCvSharp;
using VisionDebug.Core.Models;

namespace VisionDebug.Core.Services;

public static class DemoImages
{
    public static Mat Template()
    {
        var image = new Mat(128, 160, MatType.CV_8UC1, new Scalar(40));
        Cv2.Rectangle(image, new Rect(12, 15, 110, 80), new Scalar(220), -1);
        Cv2.Circle(image, new Point(45, 42), 17, new Scalar(70), -1);
        Cv2.Rectangle(image, new Rect(88, 24, 18, 40), new Scalar(100), -1);
        Cv2.Line(image, new Point(25, 108), new Point(145, 76), new Scalar(170), 5);
        Cv2.Circle(image, new Point(136, 22), 8, new Scalar(250), -1);
        return image;
    }
    public static Mat Scene()
    {
        var frame = new Mat(2048, 2448, MatType.CV_8UC1, new Scalar(40));
        using var pattern = Template();
        foreach (var (center, angle) in new[] { (new Point(350, 400), 0.0), (new Point(1150, 1100), 23.0), (new Point(2010, 1550), -137.0) })
        {
            using var transform = Cv2.GetRotationMatrix2D(new Point2f(79.5f, 63.5f), angle, 1);
            transform.Set(0, 2, transform.At<double>(0, 2) + center.X - 79.5);
            transform.Set(1, 2, transform.At<double>(1, 2) + center.Y - 63.5);
            using var warped = new Mat(); using var mask = new Mat();
            using var sourceMask = new Mat(pattern.Size(), MatType.CV_8UC1, Scalar.White);
            Cv2.WarpAffine(pattern, warped, transform, frame.Size(), InterpolationFlags.Linear);
            Cv2.WarpAffine(sourceMask, mask, transform, frame.Size(), InterpolationFlags.Nearest);
            warped.CopyTo(frame, mask);
        }
        Cv2.Line(frame, new Point(300, 1800), new Point(1600, 1800), Scalar.White, 1);
        Cv2.Line(frame, new Point(1800, 200), new Point(1800, 1500), Scalar.White, 1);
        return frame;
    }
    public static Recipe Recipe()
    {
        using var pattern = Template();
        return new Recipe {
            Name = "500万像素演示",
            Tools = new() {
                new VisionTool { Name = "零件模板匹配", TemplatePng = pattern.ImEncode(".png"), UseSearchRoi = false,
                    TemplateRoi = new ImageRoi { X = 270, Y = 336, Width = 160, Height = 128 },
                    Roi = new ImageRoi { Width = 2448, Height = 2048 }, MaxMatches = 10, MaxCandidates = 40,
                    Decision = new() { Enabled = true, Minimum = 3, Maximum = 3 } },
                new VisionTool { Kind = ToolKind.Line, Name = "两线交点", TwoLines = true,
                    Roi = new ImageRoi { X = 300, Y = 1770, Width = 1300, Height = 60 },
                    SecondRoi = new ImageRoi { X = 1770, Y = 200, Width = 60, Height = 1300 },
                    FirstLine = new() { ExpectedAngle = 0 }, SecondLine = new() { ExpectedAngle = 90 }, Decision = new() { Enabled = true } },
                new VisionTool { Kind = ToolKind.GrayStatistics, Name = "背景亮度",
                    Roi = new ImageRoi { X = 80, Y = 90, Width = 150, Height = 100 },
                    Decision = new() { Enabled = true, Minimum = 35, Maximum = 45 } },
                new VisionTool { Kind = ToolKind.Blob, Name = "零件亮斑",
                    Roi = new ImageRoi { X = 265, Y = 330, Width = 170, Height = 140 },
                    Blob = new() { Threshold = 180, MinArea = 1000 }, Decision = new() { Enabled = true, Minimum = 1, Maximum = 1 } }
            }
        };
    }
}
