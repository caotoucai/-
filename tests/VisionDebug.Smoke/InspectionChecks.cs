using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using OpenCvSharp;
using VisionDebug.App;
using VisionDebug.App.ViewModels;
using VisionDebug.Core.Models;
using VisionDebug.Core.Services;
using Rect = OpenCvSharp.Rect;

internal static partial class Program
{
    private static void TestMeasurements(string output)
    {
        using var engine = new VisionEngine();
        using var uniform = new Mat(40, 50, MatType.CV_8UC3, new Scalar(51, 51, 51));
        var gray = new VisionTool { Name = "亮度", Kind = ToolKind.GrayStatistics, Roi = new() { X = 5, Y = 6, Width = 20, Height = 20 },
            Decision = new() { Enabled = true, Minimum = 51, Maximum = 51 } };
        var recipe = new Recipe { Tools = new() { gray } };
        var measured = engine.Run(uniform, recipe);
        Check(measured.Verdict == InspectionVerdict.Ok && measured.Outcomes.Single().Value == 51 &&
            measured.Rows[0].Result.Contains("标准差 0.00") && measured.Overlays[0].Points[0].X == 5, "grayscale statistics, ROI and inclusive bounds on color input");
        gray.Decision.Minimum = null; gray.Decision.Maximum = 50;
        Check(engine.Run(uniform, recipe).Verdict == InspectionVerdict.Ng, "one-sided mean gray bound rejects a bright region");
        gray.Roi.X = int.MaxValue;
        Check(engine.Run(uniform, recipe).Verdict == InspectionVerdict.Error, "out-of-image ROI is an error rather than NG");
        recipe.Tools.Clear();
        Check(engine.Run(uniform, recipe).Verdict == InspectionVerdict.NotEvaluated, "empty recipe never produces OK");

        using var image = new Mat(50, 60, MatType.CV_8UC1, new Scalar(200));
        Cv2.Rectangle(image, new Rect(14, 15, 3, 4), new Scalar(90), -1); // exactly the threshold
        Cv2.Rectangle(image, new Rect(25, 16, 6, 8), new Scalar(20), -1); // too large
        Cv2.Rectangle(image, new Rect(34, 19, 2, 2), new Scalar(50), -1); // too small
        var blob = new VisionTool { Name = "暗斑", Kind = ToolKind.Blob, Roi = new() { X = 10, Y = 10, Width = 30, Height = 30 },
            Blob = new() { Polarity = BlobPolarity.Dark, Threshold = 90, MinArea = 12, MaxArea = 20 },
            Decision = new() { Enabled = true, Minimum = 1, Maximum = 1 } };
        recipe.Tools.Add(blob);
        var spots = engine.Run(image, recipe);
        Check(spots.Verdict == InspectionVerdict.Ok && spots.Outcomes.Single().Value == 1 && spots.Rows[1].Result.Contains("12 px²") &&
            double.Parse(spots.Rows[1].X) == 15 && double.Parse(spots.Rows[1].Y) == 16.5 && spots.Overlays[0].Points[0].X == 14,
            "dark blobs include threshold, filter by area and output original-image coordinates");
        var copied = RecipeStore.Duplicate(blob);
        copied.Roi.X += 10; copied.Decision.Maximum = 0;
        Check(blob.Roi.X == 10 && blob.Decision.Maximum == 1 && copied.Id != blob.Id && copied.Blob.Polarity == BlobPolarity.Dark, "duplicated tool owns independent configuration and ID");

        using var many = new Mat(40, 40, MatType.CV_8UC1, Scalar.Black);
        for (int y = 0; y < 11; y++) for (int x = 0; x < 11; x++) many.Set(y * 3, x * 3, (byte)255);
        blob.Roi.Assign(new Rect(0, 0, 40, 40)); blob.Blob = new() { MinArea = 1 }; blob.Decision.Minimum = 121; blob.Decision.Maximum = 121;
        var manySpots = engine.Run(many, recipe);
        Check(manySpots.Verdict == InspectionVerdict.Ok && manySpots.Overlays.Count == 100 && manySpots.Outcomes.Single().Value == 121,
            "blob display cap does not truncate the count used for judgment");

        var legacy = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "demo.vision.json")))!.AsObject();
        var tools = legacy["Tools"]!.AsArray();
        tools.RemoveAt(3); tools.RemoveAt(2);
        foreach (var tool in tools) { tool!.AsObject().Remove("Decision"); tool.AsObject().Remove("Blob"); }
        string legacyPath = Path.Combine(output, "legacy.vision.json");
        File.WriteAllText(legacyPath, legacy.ToJsonString());
        using var scene = DemoImages.Scene();
        var legacyResult = engine.Run(scene, RecipeStore.Load(legacyPath));
        Check(legacyResult.Verdict == InspectionVerdict.NotEvaluated && legacyResult.Rows.Count(r => r.Result == "匹配") == 3, "legacy recipe still detects and defaults to no rules");
        var limited = DemoImages.Recipe();
        limited.Tools[0].MaxMatches = 2;
        var limitedResult = engine.Run(scene, limited);
        Check(limitedResult.Verdict == InspectionVerdict.Error && limitedResult.Detail.Contains("无法确认匹配总数"), "truncated template count is never used as a reliable judgment");
    }

    private static string TestBatch(string output, Recipe recipe)
    {
        string samples = Path.Combine(output, "sample-images");
        Directory.CreateDirectory(samples);
        using (var good = DemoImages.Scene())
        {
            ImageFiles.SavePng(Path.Combine(samples, "01-良品.png"), good);
            using var missing = good.Clone();
            Cv2.Rectangle(missing, new Rect(1025, 985, 250, 230), new Scalar(40), -1);
            ImageFiles.SavePng(Path.Combine(samples, "02-少件.png"), missing);
            using var bright = good.Clone();
            Cv2.Rectangle(bright, recipe.Tools[2].Roi.ToRect(), new Scalar(100), -1);
            ImageFiles.SavePng(Path.Combine(samples, "03-背景偏亮.png"), bright);
            using var missingLine = good.Clone();
            Cv2.Rectangle(missingLine, recipe.Tools[1].SecondRoi.ToRect(), new Scalar(40), -1);
            ImageFiles.SavePng(Path.Combine(samples, "04-缺线.png"), missingLine);
        }

        string bad = Path.Combine(samples, "00-损坏图.png");
        File.WriteAllText(bad, "not an image");
        try
        {
            var report = BatchInspection.Run(samples, RecipeStore.Snapshot(recipe));
            Check(report.Images.Count == 5 && report.Images[0].Verdict == InspectionVerdict.Error && report.Count(InspectionVerdict.Ok) == 1 &&
                report.Count(InspectionVerdict.Ng) == 3 && report.Images[2].Detail.Contains("匹配数量") && report.Images[3].Detail.Contains("平均灰度") &&
                report.Images[4].Detail.Contains("未找到"), "mixed batch continues after a corrupt file and distinguishes missing part, brightness and missing line");
            string csv = Path.Combine(output, "批测记录.csv");
            InspectionArchive.WriteBatchCsv(csv, report);
            Check(File.ReadAllBytes(csv).Take(3).SequenceEqual(new byte[] { 239, 187, 191 }) && File.ReadAllLines(csv).Length == 6 && File.ReadAllText(csv).Contains("03-背景偏亮.png"),
                "batch CSV includes all files and readable Chinese names");
            using var cancel = new CancellationTokenSource();
            var partial = BatchInspection.Run(samples, recipe, new InlineProgress(p => { if (p.Completed == 1) cancel.Cancel(); }), cancel.Token);
            Check(partial.Canceled && partial.InputCount == 5 && partial.Images.Count == 1 && partial.Images[0].Verdict == InspectionVerdict.Error,
                "batch cancellation preserves completed records without claiming the rest were processed");
        }
        finally { File.Delete(bad); }

        string validation = Path.Combine(output, "validation-samples");
        var okDirectory = Directory.CreateDirectory(Path.Combine(validation, "OK")).FullName;
        var ngDirectory = Directory.CreateDirectory(Path.Combine(validation, "NG")).FullName;
        File.Copy(Path.Combine(samples, "01-良品.png"), Path.Combine(okDirectory, "01-良品.png"), overwrite: true);
        foreach (string name in new[] { "02-少件.png", "03-背景偏亮.png", "04-缺线.png" })
            File.Copy(Path.Combine(samples, name), Path.Combine(ngDirectory, name), overwrite: true);
        string falseReject = Path.Combine(okDirectory, "05-模拟误剔.png"), missed = Path.Combine(ngDirectory, "06-模拟漏检.png"), noVerdict = Path.Combine(ngDirectory, "07-无法解码.png");
        File.Copy(Path.Combine(samples, "02-少件.png"), falseReject, overwrite: true);
        File.Copy(Path.Combine(samples, "01-良品.png"), missed, overwrite: true);
        File.WriteAllText(noVerdict, "not an image");
        try
        {
            var report = BatchInspection.Run(validation, RecipeStore.Snapshot(recipe), mode: BatchMode.LabeledSamples);
            string csv = Path.Combine(output, "核验记录.csv");
            InspectionArchive.WriteBatchCsv(csv, report);
            string rows = File.ReadAllText(csv);
            Check(report.Mode == BatchMode.LabeledSamples && report.Count(SampleCheck.Correct) == 4 && report.Count(SampleCheck.FalseReject) == 1 &&
                report.Count(SampleCheck.Missed) == 1 && report.Count(SampleCheck.Inconclusive) == 1 && rows.Contains("\"OK\",\"NG\",\"漏检\"") &&
                rows.Contains("\"NG\",\"OK\",\"误剔\""), "labeled samples report misclassifications and keep invalid readings out of both error counts");
        }
        finally { File.Delete(falseReject); File.Delete(missed); File.Delete(noVerdict); }
        return samples;
    }

    private static async Task TestInspectionUiAsync(string output, string samples, MainWindow window, MainViewModel vm, FrameworkElement root)
    {
        var tabs = (TabControl)window.FindName("SettingsTabs");
        vm.SelectedTool = vm.Tools[3];
        Render(root, Path.Combine(output, "blob-settings.png"), 1480, 880);
        vm.SelectedTool = vm.Tools[0];
        tabs.SelectedIndex = 1;
        Render(root, Path.Combine(output, "decision-settings.png"), 1480, 880);
        var maximum = (TextBox)window.FindName("DecisionMaximum");
        maximum.Text = "";
        maximum.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        Check(vm.SelectedTool.Decision.Maximum == null && vm.HasRecipeEdits(), "clearing a judgment bound through WPF creates an unbounded side and tracks modification");
        maximum.Text = "3";
        maximum.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        Check(!vm.HasRecipeEdits(), "restoring judgment settings clears recipe modification");

        await vm.InspectFolderAsync(samples);
        Check(vm.OutputTab == 1 && vm.BatchRows.Count == 4 && vm.BatchStatus.Contains("OK 1") && vm.BatchStatus.Contains("NG 3"), "WPF batch UI shows per-file results and correct totals");
        Render(root, Path.Combine(output, "batch-results.png"), 1480, 880);
        vm.SelectedBatchFilter = vm.BatchFilters.Single(filter => filter.Verdict == InspectionVerdict.Ng);
        Check(vm.BatchRows.All(row => row.Verdict == InspectionVerdict.Ng) && vm.BatchRows.Count == 3, "batch filter displays only NG records");
        // Prove replay and evidence use the historical recipe even if the current one changes.
        vm.Tools[0].Decision.Maximum = 2;
        vm.SelectedBatchImage = vm.BatchRows.Single(row => row.FileName.StartsWith("02-", StringComparison.Ordinal));
        vm.ReviewBatchCommand.Execute(null); await WaitIdleAsync(vm);
        Check(vm.OutputTab == 0 && vm.InspectionStatus == "NG" && vm.ImageSource.EndsWith("02-少件.png"), "review reruns with the batch snapshot and renders the selected image");
        string path = Path.Combine(output, "少件证据.zip");
        await vm.ExportEvidenceToAsync(path);
        using (var zip = ZipFile.OpenRead(path))
        {
            Check(zip.Entries.Count == 5, "evidence archive includes two PNGs, report, CSV and the recipe snapshot");
            using var metadata = JsonDocument.Parse(zip.GetEntry("inspection.json")!.Open());
            using var historical = JsonDocument.Parse(zip.GetEntry("recipe.vision.json")!.Open());
            using var original = Decode(zip.GetEntry("original.png")!);
            using var annotated = Decode(zip.GetEntry("annotated.png")!);
            var sampled = original.At<byte>(5, 5);
            var marked = annotated.At<Vec3b>(10, 10);
            Check(metadata.RootElement.GetProperty("Verdict").GetString() == "Ng" && metadata.RootElement.GetProperty("Source").GetString()!.EndsWith("02-少件.png") &&
                historical.RootElement.GetProperty("Tools")[0].GetProperty("Decision").GetProperty("Maximum").GetInt32() == 3 &&
                !original.Empty() && annotated.Size() == original.Size() && sampled == 40 && (marked.Item0 != 40 || marked.Item1 != 40 || marked.Item2 != 40),
                "archive imagery has original dimensions and labels, and provenance matches the run rather than current configuration");
        }
        vm.Tools[0].Decision.Maximum = 3;
        tabs.SelectedIndex = 0;
        Render(root, Path.Combine(output, "ng-review.png"), 1150, 680);
        vm.VerifySamples = true;
        await vm.InspectFolderAsync(Path.Combine(output, "validation-samples"));
        Check(vm.HasSampleCheck && vm.SampleCheckSummary.Contains("一致 4") && vm.BatchFilters.Any(filter => filter.Check == SampleCheck.Missed),
            "WPF sample verification shows agreement counts and dedicated filters");
        Render(root, Path.Combine(output, "sample-validation.png"), 1480, 880);

        static Mat Decode(ZipArchiveEntry entry)
        {
            using var stream = entry.Open(); using var bytes = new MemoryStream(); stream.CopyTo(bytes);
            return Cv2.ImDecode(bytes.ToArray(), entry.Name == "original.png" ? ImreadModes.Grayscale : ImreadModes.Color);
        }
    }

    private sealed class InlineProgress(Action<BatchProgress> report) : IProgress<BatchProgress>
    {
        public void Report(BatchProgress value) => report(value);
    }
}
