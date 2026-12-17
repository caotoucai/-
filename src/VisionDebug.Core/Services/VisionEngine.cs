using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using IndustrialVision;
using OpenCvSharp;
using VisionDebug.Core.Models;

namespace VisionDebug.Core.Services;

public enum InspectionVerdict { NotEvaluated, Ok, Ng, Error }

public static class InspectionVerdictLabels
{
    public static string Label(this InspectionVerdict verdict) => verdict switch
    {
        InspectionVerdict.Ok => "OK", InspectionVerdict.Ng => "NG", InspectionVerdict.Error => "异常", _ => "未判定"
    };
}

public sealed record ResultRow(string Tool, string Result, string X, string Y, string Angle, string Similarity, string Time, string Decision = "");
public sealed record ImageOverlay(Point2d[] Points, string Label, string Color, bool Closed = false);
public sealed record ToolOutcome(string ToolId, string Tool, InspectionVerdict Verdict, string Detail, double? Value, double ElapsedMilliseconds);
public sealed class InspectionResult
{
    public List<ResultRow> Rows { get; } = new();
    public List<ImageOverlay> Overlays { get; } = new();
    public List<ToolOutcome> Outcomes { get; } = new();
    public double ElapsedMilliseconds { get; internal set; }
    public InspectionVerdict Verdict { get; private set; }
    public string Detail { get; private set; } = "未启用视觉工具";

    internal void Complete()
    {
        var errors = Outcomes.Where(o => o.Verdict == InspectionVerdict.Error).ToArray();
        var failures = Outcomes.Where(o => o.Verdict == InspectionVerdict.Ng).ToArray();
        if (errors.Length > 0 || failures.Length > 0)
        {
            var issues = errors.Concat(failures).ToArray();
            Verdict = errors.Length > 0 ? InspectionVerdict.Error : InspectionVerdict.Ng;
            Detail = string.Join("；", issues.Take(3).Select(o => $"{o.Tool}：{o.Detail}")) + (issues.Length > 3 ? $"；另有 {issues.Length - 3} 项" : "");
            return;
        }
        int passed = Outcomes.Count(o => o.Verdict == InspectionVerdict.Ok);
        Verdict = passed > 0 ? InspectionVerdict.Ok : InspectionVerdict.NotEvaluated;
        Detail = passed > 0 ? $"全部 {passed} 项判定通过" : Outcomes.Count == 0 ? "未启用视觉工具" : "未启用判定规则";
    }
}

// 独立于 WPF 的视觉执行器；模板只在像素或角度参数变化时重建。
public sealed class VisionEngine : IDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<string, (string Key, VisionTemplate Template)> templates = new();

    public void Prepare(Recipe recipe)
    {
        lock (gate)
        {
            recipe.Validate();
            PruneTemplates(recipe);
            foreach (var tool in recipe.Tools.Where(t => t.Enabled && t.Kind == ToolKind.TemplateMatch && t.TemplatePng != null)) GetTemplate(tool);
        }
    }

    private void PruneTemplates(Recipe recipe)
    {
        var ids = recipe.Tools.Where(t => t.Enabled && t.Kind == ToolKind.TemplateMatch && t.TemplatePng != null).Select(t => t.Id).ToHashSet();
        foreach (string id in templates.Keys.Where(id => !ids.Contains(id)).ToArray())
        { templates[id].Template.Dispose(); templates.Remove(id); }
    }

    private VisionTemplate GetTemplate(VisionTool tool)
    {
        if (tool.TemplatePng == null) throw new InvalidOperationException("请先框选并建立模板。");
        string key = Convert.ToHexString(SHA256.HashData(tool.TemplatePng)) + JsonSerializer.Serialize(tool.TemplateSettings);
        if (templates.TryGetValue(tool.Id, out var existing) && existing.Key == key) return existing.Template;
        using var pixels = Cv2.ImDecode(tool.TemplatePng, ImreadModes.Grayscale);
        var template = VisionTemplate.Create(pixels, new Rect(0, 0, pixels.Width, pixels.Height), tool.TemplateSettings);
        try { template.WarmUp(); }
        catch { template.Dispose(); throw; }
        if (templates.TryGetValue(tool.Id, out existing)) existing.Template.Dispose();
        templates[tool.Id] = (key, template);
        return template;
    }

    private sealed record Reading(string Status, string X = "", string Y = "", string Angle = "", double? Value = null,
        string? Missing = null, string? Unreliable = null);

    public InspectionResult Run(Mat image, Recipe recipe) => Run(image, recipe, CancellationToken.None);

    public InspectionResult Run(Mat image, Recipe recipe, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            var total = Stopwatch.StartNew();
            var output = new InspectionResult();
            PruneTemplates(recipe);
            foreach (var tool in recipe.Tools.Where(t => t.Enabled))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var timer = Stopwatch.StartNew();
                int rowIndex = output.Rows.Count;
                try
                {
                    Recipe.ValidateTool(tool);
                    var reading = tool.Kind switch
                    {
                        ToolKind.TemplateMatch => MeasureTemplate(image, tool, output),
                        ToolKind.Line => MeasureLine(image, tool, output),
                        ToolKind.GrayStatistics => MeasureGray(image, tool, output),
                        ToolKind.Blob => MeasureBlobs(image, tool, output, cancellationToken),
                        _ => throw new InvalidOperationException("未知工具。")
                    };
                    var (verdict, detail) = Judge(tool, reading);
                    double ms = timer.Elapsed.TotalMilliseconds;
                    output.Outcomes.Add(new(tool.Id, tool.Name, verdict, detail, reading.Value, ms));
                    output.Rows.Insert(rowIndex, new(tool.Name, reading.Status, reading.X, reading.Y, reading.Angle, "", $"{ms:F2}", verdict.Label()));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    double ms = timer.Elapsed.TotalMilliseconds;
                    output.Outcomes.Add(new(tool.Id, tool.Name, InspectionVerdict.Error, ex.Message, null, ms));
                    output.Rows.Insert(rowIndex, new(tool.Name, "错误：" + ex.Message, "", "", "", "", $"{ms:F2}", InspectionVerdict.Error.Label()));
                }
            }
            output.ElapsedMilliseconds = total.Elapsed.TotalMilliseconds;
            output.Complete();
            return output;
        }
    }

    private static (InspectionVerdict Verdict, string Detail) Judge(VisionTool tool, Reading reading)
    {
        if (!tool.Decision.Enabled) return (InspectionVerdict.NotEvaluated, reading.Status);
        if (reading.Unreliable != null) return (InspectionVerdict.Error, reading.Unreliable);
        if (reading.Missing != null) return (InspectionVerdict.Ng, reading.Missing);
        if (!tool.UsesDecisionRange) return (InspectionVerdict.Ok, reading.Status);
        double value = reading.Value ?? throw new InvalidOperationException("工具未输出规则所需的数值。");
        var (min, max) = (tool.Decision.Minimum, tool.Decision.Maximum);
        if (value < min || value > max)
        {
            string bound = min.HasValue && max.HasValue ? $"[{min:0.###}, {max:0.###}]" : min.HasValue ? $"≥ {min:0.###}" : $"≤ {max:0.###}";
            return (InspectionVerdict.Ng, $"{tool.DecisionMetric}为 {value:0.###}，要求 {bound}");
        }
        return (InspectionVerdict.Ok, reading.Status);
    }

    private Reading MeasureTemplate(Mat image, VisionTool tool, InspectionResult output)
    {
        var result = TemplateMatcher.Detect(image, GetTemplate(tool), new MatchOptions {
            SearchRoi = tool.UseSearchRoi ? tool.Roi.ToRect() : null,
            MinSimilarity = tool.MinSimilarity, MaxMatches = tool.MaxMatches, MaxCandidates = tool.MaxCandidates,
            CoarseThreshold = tool.CoarseThreshold, MinCenterDistance = tool.MinCenterDistance });
        bool limited = result.CandidateLimitReached || result.MatchLimitReached;
        int index = 0;
        foreach (var match in result.Matches)
        {
            index++;
            output.Rows.Add(new(tool.Name + $" #{index}", "匹配", $"{match.X:F2}", $"{match.Y:F2}", $"{match.Angle:F1}°", $"{match.Similarity:F4}", ""));
            AddCross(output, match.OutputPoint, 10, $"输出 #{index}");
            output.Overlays.Add(new(match.Bounds.Points().Select(p => new Point2d(p.X, p.Y)).ToArray(), $"#{index}  {match.Similarity:F3}  {match.Angle:F0}°", "#34D399", true));
        }
        return new($"找到 {result.Count} 个" + (limited ? "（达到数量上限）" : ""), Value: result.Count,
            Unreliable: limited ? "达到候选或目标数量上限，无法确认匹配总数；请提高上限后重试" : null);
    }

    private static Reading MeasureLine(Mat image, VisionTool tool, InspectionResult output)
    {
        if (tool.TwoLines)
        {
            var cross = LineDetector.FindIntersection(image, tool.Roi.ToRect(), tool.SecondRoi.ToRect(), tool.FirstLine, tool.SecondLine);
            if (cross.First != null) AddLine(output, cross.First, tool.Name + " · 1");
            if (cross.Second != null) AddLine(output, cross.Second, tool.Name + " · 2");
            string status = cross.Status switch { IntersectionStatus.Success => "交点", IntersectionStatus.Parallel => "平行/夹角过小", IntersectionStatus.FirstLineNotFound => "第一条线未找到", _ => "第二条线未找到" };
            if (cross.Point is not Point2d p) return new(status, Missing: status);
            AddCross(output, p, 12, "交点");
            return new(status, $"{p.X:F2}", $"{p.Y:F2}");
        }

        var line = LineDetector.FindLine(image, tool.Roi.ToRect(), tool.FirstLine);
        if (line == null) return new("未找到直线", Missing: "未找到直线");
        AddLine(output, line, tool.Name);
        return new($"长度 {line.Length:F1}px / RMS {line.RmsError:F2}px", $"{line.Start.X:F2}", $"{line.Start.Y:F2}", $"{line.Angle:F2}°", line.Length);
    }

    private static Reading MeasureGray(Mat image, VisionTool tool, InspectionResult output)
    {
        var roi = tool.Roi.ToRect();
        var (mean, deviation, min, max) = RegionMeasurements.Gray(image, roi);
        AddBox(output, roi, $"{tool.Name} · 均值 {mean:F1}", "#22D3EE");
        return new($"均值 {mean:F2} / 标准差 {deviation:F2} / 最小 {min:F0} / 最大 {max:F0}", Value: mean);
    }

    private static Reading MeasureBlobs(Mat image, VisionTool tool, InspectionResult output, CancellationToken cancellationToken)
    {
        var result = RegionMeasurements.Blobs(image, tool.Roi.ToRect(), tool.Blob, cancellationToken);
        int index = 0;
        foreach (var blob in result.Displayed)
        {
            string number = $"#{++index}";
            output.Rows.Add(new($"{tool.Name} {number}", $"面积 {blob.Area} px²", $"{blob.Center.X:F2}", $"{blob.Center.Y:F2}", "", "", ""));
            AddBox(output, blob.Bounds, $"{number} · {blob.Area} px²", "#C084FC");
        }
        string limit = result.Count > result.Displayed.Length ? $" · 仅列出面积最大的 {result.Displayed.Length} 个" : "";
        return new($"找到 {result.Count} 个 · 总面积 {result.TotalArea} px²{limit}", Value: result.Count);
    }

    private static void AddBox(InspectionResult output, Rect r, string label, string color) => output.Overlays.Add(new(new[] {
        new Point2d(r.X, r.Y), new Point2d(r.Right, r.Y), new Point2d(r.Right, r.Bottom), new Point2d(r.X, r.Bottom) }, label, color, true));

    private static void AddCross(InspectionResult output, Point2d p, int size, string label)
    {
        output.Overlays.Add(new(new[] { new Point2d(p.X - size, p.Y), new Point2d(p.X + size, p.Y) }, label, "#FB7185"));
        output.Overlays.Add(new(new[] { new Point2d(p.X, p.Y - size), new Point2d(p.X, p.Y + size) }, "", "#FB7185"));
    }
    private static void AddLine(InspectionResult output, DetectedLine line, string label) => output.Overlays.Add(new(new[] { line.Start, line.End }, label, "#38BDF8"));
    public void Dispose()
    {
        lock (gate) { foreach (var item in templates.Values) item.Template.Dispose(); templates.Clear(); }
    }
}
