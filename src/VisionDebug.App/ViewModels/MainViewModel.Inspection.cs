using System.Windows.Media.Imaging;
using Microsoft.Win32;
using VisionDebug.App.Infrastructure;
using VisionDebug.Core.Models;
using VisionDebug.Core.Services;

namespace VisionDebug.App.ViewModels;

public sealed record BatchFilterOption(string Label, InspectionVerdict? Verdict = null, SampleCheck? Check = null);

public sealed partial class MainViewModel
{
    private InspectionRecord? lastInspection;
    private int outputTab;
    private string imageSource = "", batchStatus = "选择图像文件夹，用当前配方逐张检测。";
    private BatchReport? batchReport;
    private Recipe? batchSnapshot;
    private CancellationTokenSource? batchCancellation;
    private BatchFilterOption? batchFilter;
    private BatchImageResult? selectedBatchImage;
    private bool verifySamples;

    private static readonly BatchFilterOption[] ResultFilters =
    {
        new("全部"), new("仅 OK", InspectionVerdict.Ok), new("仅 NG", InspectionVerdict.Ng),
        new("仅异常", InspectionVerdict.Error), new("仅未判定", InspectionVerdict.NotEvaluated)
    };
    private static readonly BatchFilterOption[] SampleFilters = ResultFilters.Concat(new BatchFilterOption[]
    {
        new("仅误剔", Check: SampleCheck.FalseReject), new("仅漏检", Check: SampleCheck.Missed),
        new("无有效判定", Check: SampleCheck.Inconclusive)
    }).ToArray();

    public AsyncCommand BatchCommand { get; }
    public AsyncCommand CancelBatchCommand { get; }
    public AsyncCommand ReviewBatchCommand { get; }
    public AsyncCommand ExportBatchCommand { get; }
    public AsyncCommand ExportEvidenceCommand { get; }
    public int OutputTab { get => outputTab; set => Set(ref outputTab, value); }
    public string ImageSource { get => imageSource; private set => Set(ref imageSource, value); }
    public string InspectionStatus => lastInspection?.Result.Verdict.Label() ?? "待检测";
    public string InspectionSummary => lastInspection is { } entry
        ? $"{entry.Result.Detail} · {entry.Recipe.Name} · {entry.Result.ElapsedMilliseconds:F1} ms"
        : "运行一次或开启采集时检测，查看当前图像的结果。";
    public string BatchStatus { get => batchStatus; private set => Set(ref batchStatus, value); }
    public string BatchFolder => batchReport?.Folder ?? "";
    public bool VerifySamples
    {
        get => verifySamples;
        set
        {
            if (Set(ref verifySamples, value) && batchReport == null)
                BatchStatus = value ? "选择包含 OK 和 NG 两个子目录的样本文件夹。" : "选择图像文件夹，用当前配方逐张检测。";
        }
    }
    public bool HasSampleCheck => batchReport?.Mode == BatchMode.LabeledSamples && batchReport.Images.Count > 0;
    public string SampleCheckSummary => !HasSampleCheck ? "" :
        $"样本核验 · 一致 {batchReport!.Count(SampleCheck.Correct)}  误剔 {batchReport.Count(SampleCheck.FalseReject)}  漏检 {batchReport.Count(SampleCheck.Missed)}  无有效判定 {batchReport.Count(SampleCheck.Inconclusive)}";
    public IReadOnlyList<BatchFilterOption> BatchFilters => batchReport?.Mode == BatchMode.LabeledSamples ? SampleFilters : ResultFilters;
    public BatchFilterOption SelectedBatchFilter
    {
        get => batchFilter ?? BatchFilters[0];
        set { if (value != null && Set(ref batchFilter, value)) UpdateBatchRows(); }
    }
    public IReadOnlyList<BatchImageResult> BatchRows { get; private set; } = Array.Empty<BatchImageResult>();
    public BatchImageResult? SelectedBatchImage { get => selectedBatchImage; set { if (Set(ref selectedBatchImage, value)) RaiseCommands(); } }

    private void Present(InspectionResult result, Recipe snapshot)
    {
        lastInspection = new(DateTimeOffset.Now, ImageSource, snapshot, result);
        Results.Clear(); foreach (var row in result.Rows) Results.Add(row);
        Overlays = result.Overlays;
        OnChanged(nameof(InspectionStatus)); OnChanged(nameof(InspectionSummary)); ExportEvidenceCommand.Raise();
    }

    private void ClearInspection()
    {
        if (lastInspection == null) return;
        lastInspection = null;
        Results.Clear(); Overlays = Array.Empty<ImageOverlay>();
        OnChanged(nameof(InspectionStatus)); OnChanged(nameof(InspectionSummary)); ExportEvidenceCommand.Raise();
    }

    private Task ChooseBatchFolderAsync()
    {
        var dialog = new OpenFolderDialog { Title = VerifySamples ? "选择包含 OK 和 NG 子目录的样本文件夹" : "选择待批测的图像文件夹" };
        return dialog.ShowDialog() == true ? RunBatchFolderAsync(dialog.FolderName) : Task.CompletedTask;
    }

    internal Task InspectFolderAsync(string folder) => CanEdit ? PerformAsync(() => RunBatchFolderAsync(folder)) : Task.CompletedTask;

    private async Task RunBatchFolderAsync(string folder)
    {
        var snapshot = CurrentSnapshot();
        BatchMode mode = VerifySamples ? BatchMode.LabeledSamples : BatchMode.Folder;
        using var cancellation = new CancellationTokenSource();
        batchCancellation = cancellation;
        OutputTab = 1;
        BatchStatus = "正在读取文件夹…";
        RaiseCommands();
        var progress = new Progress<BatchProgress>(item =>
        {
            if (batchCancellation == cancellation && !cancellation.IsCancellationRequested)
                BatchStatus = $"批测中 · {item.Completed} / {item.Total} · {snapshot.Name}";
        });
        try
        {
            var report = await Task.Run(() => BatchInspection.Run(folder, snapshot, progress, cancellation.Token, mode));
            batchReport = report;
            batchSnapshot = snapshot;
            OnChanged(nameof(BatchFolder)); OnChanged(nameof(HasSampleCheck)); OnChanged(nameof(SampleCheckSummary));
            batchFilter = BatchFilters[0];
            OnChanged(nameof(BatchFilters)); OnChanged(nameof(SelectedBatchFilter));
            UpdateBatchRows();
            string tally = $"OK {report.Count(InspectionVerdict.Ok)}  NG {report.Count(InspectionVerdict.Ng)}  异常 {report.Count(InspectionVerdict.Error)}  未判定 {report.Count(InspectionVerdict.NotEvaluated)}";
            BatchStatus = report.InputCount == 0 ? (report.Canceled ? "已取消读取文件夹。" : "文件夹内没有支持的图像。") :
                $"{(report.Canceled ? "已取消" : "已完成")} {report.Images.Count}/{report.InputCount} · {tally}";
            Log(BatchStatus);
        }
        catch
        {
            BatchStatus = batchReport == null ? "批测未完成。" : "批测未完成，仍显示上一次的结果。";
            throw;
        }
        finally { batchCancellation = null; RaiseCommands(); }
    }

    internal void CancelBatch()
    {
        if (batchCancellation is not { IsCancellationRequested: false } active) return;
        active.Cancel();
        BatchStatus = "正在取消，已完成的结果将保留…";
        CancelBatchCommand.Raise();
    }

    private void UpdateBatchRows()
    {
        var images = batchReport?.Images ?? Array.Empty<BatchImageResult>();
        var filter = SelectedBatchFilter;
        BatchRows = filter.Verdict is { } verdict ? images.Where(image => image.Verdict == verdict).ToArray() :
            filter.Check is { } check ? images.Where(image => image.Check == check).ToArray() : images;
        SelectedBatchImage = null;
        OnChanged(nameof(BatchRows));
    }

    private async Task ReviewBatchImageAsync()
    {
        var item = SelectedBatchImage!;
        var snapshot = batchSnapshot!;
        var work = await Task.Run(() =>
        {
            var pixels = ImageFiles.Load(item.Path);
            try { return (Pixels: pixels, Bitmap: ToBitmap(pixels), Result: engine.Run(pixels, snapshot)); }
            catch { pixels.Dispose(); throw; }
        });
        ReplaceImage(work.Pixels, work.Bitmap, item.Path, item.FileName);
        Present(work.Result, snapshot);
        OutputTab = 0;
        Log($"已用批测配方复测 {item.FileName}：{work.Result.Verdict.Label()}" +
            (work.Result.Verdict != item.Verdict ? $"（原批测结论：{item.Status}）" : ""));
    }

    private async Task ExportBatchAsync()
    {
        var dialog = new SaveFileDialog { Filter = "CSV 报表|*.csv", DefaultExt = ".csv", FileName = $"批测_{DateTime.Now:yyyyMMdd_HHmmss}.csv" };
        if (dialog.ShowDialog() != true) return;
        var report = batchReport!;
        await Task.Run(() => InspectionArchive.WriteBatchCsv(dialog.FileName, report));
        Log($"完整批测报表已保存，共 {report.Images.Count} 张图像。");
    }

    private async Task ExportEvidenceAsync()
    {
        var entry = lastInspection!;
        var dialog = new SaveFileDialog { Filter = "检测证据包|*.zip", DefaultExt = ".zip",
            FileName = $"{SuggestedName(entry.Recipe.Name, "检测")}_{entry.InspectedAt:yyyyMMdd_HHmmss}.zip" };
        if (dialog.ShowDialog() != true) return;
        await ExportEvidenceToAsync(dialog.FileName);
        Log("已保存证据包：原图、标注图、结果及本次运行的配方。");
    }

    internal Task ExportEvidenceToAsync(string path)
    {
        var record = lastInspection ?? throw new InvalidOperationException("请先完成一次检测。");
        var original = Image!;
        var annotated = InspectionImage.Annotate(original, record.Result);
        return Task.Run(() => InspectionArchive.WriteEvidence(path, record, InspectionImage.Png(original), InspectionImage.Png(annotated)));
    }

    private static string SuggestedName(string name, string fallback)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).Take(60).ToArray()).Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(clean) ? fallback : clean;
    }
}
