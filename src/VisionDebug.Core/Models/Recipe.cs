using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using IndustrialVision;
using OpenCvSharp;

namespace VisionDebug.Core.Models;

public enum ToolKind { TemplateMatch, Line, GrayStatistics, Blob }
public enum AcquisitionMode { Continuous, SoftwareTrigger, ExternalLine0 }
public enum BlobPolarity { Bright, Dark }

public sealed class BlobSettings
{
    public BlobPolarity Polarity { get; set; }
    public int Threshold { get; set; } = 128;
    public int MinArea { get; set; } = 25;
    public int MaxArea { get; set; } // 0 = no upper limit
}

public sealed class DecisionSettings : ObservableObject
{
    private bool enabled;
    public bool Enabled { get => enabled; set => Set(ref enabled, value); }
    public double? Minimum { get; set; } = 1;
    public double? Maximum { get; set; }
}

public sealed class ImageRoi : ObservableObject
{
    private int x, y, width = 200, height = 150;
    public int X { get => x; set => Set(ref x, value); }
    public int Y { get => y; set => Set(ref y, value); }
    public int Width { get => width; set => Set(ref width, value); }
    public int Height { get => height; set => Set(ref height, value); }
    public Rect ToRect() => new(X, Y, Width, Height);
    public void Assign(Rect r) { X = r.X; Y = r.Y; Width = r.Width; Height = r.Height; }
    public void Validate() { if (X < 0 || Y < 0 || Width <= 0 || Height <= 0) throw new ArgumentException("ROI 坐标不能为负，宽高必须大于零。"); }
}

public sealed class VisionTool : ObservableObject
{
    private string name = "模板匹配";
    private bool enabled = true;
    private bool twoLines;
    private bool useSearchRoi = true;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => name; set => Set(ref name, value); }
    public bool Enabled { get => enabled; set => Set(ref enabled, value); }
    public ToolKind Kind { get; set; }
    public bool TwoLines
    {
        get => twoLines;
        set
        {
            if (!Set(ref twoLines, value)) return;
            OnChanged(nameof(UsesDecisionRange));
            OnChanged(nameof(DecisionMetric));
        }
    }
    public bool UseSearchRoi { get => useSearchRoi; set => Set(ref useSearchRoi, value); }
    public ImageRoi Roi { get; set; } = new();
    public ImageRoi SecondRoi { get; set; } = new() { X = 240 };
    public ImageRoi TemplateRoi { get; set; } = new();
    // 保存原始模板像素而非绝对路径，移动整个配方仍然可以使用。
    public byte[]? TemplatePng { get; set; }
    public TemplateOptions TemplateSettings { get; set; } = new();
    [JsonIgnore] public double OutputOffsetX { get => TemplateSettings.OutputOffsetX; set { TemplateSettings.OutputOffsetX = value; OnChanged(); } }
    [JsonIgnore] public double OutputOffsetY { get => TemplateSettings.OutputOffsetY; set { TemplateSettings.OutputOffsetY = value; OnChanged(); } }
    public double MinSimilarity { get; set; } = .8;
    public int MaxMatches { get; set; } = 20;
    public int MaxCandidates { get; set; } = 80;
    public double CoarseThreshold { get; set; } = .45;
    public double MinCenterDistance { get; set; }
    public LineOptions FirstLine { get; set; } = new();
    public LineOptions SecondLine { get; set; } = new() { ExpectedAngle = 90 };
    public BlobSettings Blob { get; set; } = new();
    public DecisionSettings Decision { get; set; } = new();
    [JsonIgnore] public string KindLabel => LabelFor(Kind);
    [JsonIgnore] public bool UsesDecisionRange => Kind != ToolKind.Line || !TwoLines;
    [JsonIgnore] public string DecisionMetric => Kind switch
    {
        ToolKind.TemplateMatch => "匹配数量（个）",
        ToolKind.Line => TwoLines ? "找到两条线且能求出交点" : "直线长度（px）",
        ToolKind.GrayStatistics => "平均灰度（0–255）",
        ToolKind.Blob => "筛选后的斑点数量（个）",
        _ => ""
    };
    public static string LabelFor(ToolKind kind) => kind switch
    {
        ToolKind.TemplateMatch => "模板匹配", ToolKind.Line => "找直线",
        ToolKind.GrayStatistics => "灰度统计", ToolKind.Blob => "斑点检测", _ => "未知工具"
    };
    [JsonIgnore] public string TemplateStatus => TemplatePng == null ? "尚未建立模板" : $"模板已建立 · {TemplatePng.Length / 1024.0:F1} KB";
    public void NotifyTemplateChanged() => OnChanged(nameof(TemplateStatus));
}

public sealed class CameraRecipe
{
    public string ProviderId { get; set; } = "demo";
    public string DeviceId { get; set; } = "demo-5mp";
    public AcquisitionMode Mode { get; set; }
    public Dictionary<string, double> Parameters { get; set; } = new();
}

public sealed class Recipe : ObservableObject
{
    private string name = "新配方";
    public int Version { get; set; } = 1;
    public string Name { get => name; set => Set(ref name, value); }
    public CameraRecipe Camera { get; set; } = new();
    public ObservableCollection<VisionTool> Tools { get; set; } = new();

    public void Validate()
    {
        if (Version != 1) throw new InvalidDataException("不支持的配方版本。");
        if (string.IsNullOrWhiteSpace(Name) || Tools == null || Tools.Count > 100 || Camera?.Parameters == null)
            throw new InvalidDataException("配方缺少必要字段或工具数量超过 100。");
        if (!Enum.IsDefined(Camera.Mode)) throw new InvalidDataException("无效采集模式。");
        foreach (var value in Camera.Parameters.Values) if (!double.IsFinite(value)) throw new InvalidDataException("无效相机参数。");
        var ids = new HashSet<string>();
        foreach (var tool in Tools)
        {
            if (tool == null || string.IsNullOrWhiteSpace(tool.Id) || !ids.Add(tool.Id)) throw new InvalidDataException("配方工具标识无效或重复。");
            ValidateTool(tool);
        }
    }

    internal static void ValidateTool(VisionTool tool)
    {
        if (!Enum.IsDefined(tool.Kind) || tool.Roi == null || tool.SecondRoi == null || tool.TemplateRoi == null || tool.Decision == null)
            throw new InvalidDataException("配方工具数据无效。");
        tool.Roi.Validate();
        if (tool.Kind == ToolKind.TemplateMatch)
        {
            if (tool.TemplateSettings == null) throw new InvalidDataException("配方模板数据无效。");
            tool.TemplateRoi.Validate();
            if (tool.TemplatePng?.Length > 20_000_000) throw new InvalidDataException("模板文件过大。");
            ValidateTemplate(tool);
        }
        if (tool.Kind == ToolKind.Line)
        {
            ValidateLine(tool.FirstLine);
            if (tool.TwoLines)
            {
                tool.SecondRoi.Validate();
                ValidateLine(tool.SecondLine);
            }
        }
        if (tool.Kind == ToolKind.Blob && (tool.Blob == null || !Enum.IsDefined(tool.Blob.Polarity) || tool.Blob.Threshold is < 0 or > 255 ||
            tool.Blob.MinArea < 1 || tool.Blob.MaxArea < 0 || (tool.Blob.MaxArea > 0 && tool.Blob.MaxArea < tool.Blob.MinArea)))
            throw new ArgumentException("斑点阈值应为 0～255，最小面积应大于 0，最大面积为 0 或不小于最小面积。");

        if (!tool.Decision.Enabled || !tool.UsesDecisionRange) return;
        var (min, max) = (tool.Decision.Minimum, tool.Decision.Maximum);
        if ((!min.HasValue && !max.HasValue) || min > max || !ValidBound(min) || !ValidBound(max))
            throw new ArgumentException($"“{tool.DecisionMetric}”的判定上下限无效，请至少填写一项，且下限不能大于上限。");

        bool ValidBound(double? value) => !value.HasValue ||
            (double.IsFinite(value.Value) && value >= 0 && (tool.Kind switch
            {
                ToolKind.TemplateMatch or ToolKind.Blob => value <= int.MaxValue && value.Value == Math.Truncate(value.Value),
                ToolKind.GrayStatistics => value <= 255,
                _ => true
            }));
    }

    private static void ValidateTemplate(VisionTool tool)
    {
        var s = tool.TemplateSettings;
        if (!double.IsFinite(s.OutputOffsetX) || !double.IsFinite(s.OutputOffsetY))
            throw new ArgumentException($"{tool.Name}：输出定位点偏移必须为有限数值。");
        if (!double.IsFinite(s.MinAngle) || !double.IsFinite(s.MaxAngle) || s.MinAngle < -180 || s.MaxAngle > 180 || s.MinAngle > s.MaxAngle ||
            !double.IsFinite(s.FineAngleStep) || !double.IsFinite(s.CoarseAngleStep) || s.FineAngleStep <= 0 || s.CoarseAngleStep < s.FineAngleStep || s.CoarseAngleStep > 180 ||
            (s.MaxAngle - s.MinAngle) / s.FineAngleStep > 3600 || !double.IsFinite(s.CoarseScale) || s.CoarseScale <= 0 || s.CoarseScale > 1)
            throw new ArgumentException($"{tool.Name}：旋转范围必须在 -180～180°，步长和缩放比例无效。");
        if (!double.IsFinite(tool.MinSimilarity) || tool.MinSimilarity <= 0 || tool.MinSimilarity > 1 ||
            !double.IsFinite(tool.CoarseThreshold) || tool.CoarseThreshold <= 0 || tool.CoarseThreshold > 1 ||
            tool.MaxMatches <= 0 || tool.MaxCandidates < tool.MaxMatches || tool.MaxCandidates > 10000 || !double.IsFinite(tool.MinCenterDistance) || tool.MinCenterDistance < 0)
            throw new ArgumentException($"{tool.Name}：相似度应为 0～1，候选数应大于等于最大目标数。");
    }

    private static void ValidateLine(LineOptions? line)
    {
        if (line == null || !double.IsFinite(line.CannyLow) || !double.IsFinite(line.CannyHigh) || line.CannyLow < 0 || line.CannyHigh <= line.CannyLow ||
            line.HoughThreshold <= 0 || !double.IsFinite(line.MinLength) || line.MinLength <= 0 || !double.IsFinite(line.MaxGap) || line.MaxGap < 0 ||
            !double.IsFinite(line.FitDistance) || line.FitDistance <= 0 || !double.IsFinite(line.AngleTolerance) || line.AngleTolerance < 0 || line.AngleTolerance > 90 ||
            (line.ExpectedAngle.HasValue && !double.IsFinite(line.ExpectedAngle.Value))) throw new ArgumentException("直线参数无效。");
    }
}
