using System.Diagnostics;
using VisionDebug.Core.Models;

namespace VisionDebug.Core.Services;

public enum BatchMode { Folder, LabeledSamples }
public enum SampleCheck { None, Correct, FalseReject, Missed, Inconclusive }

public sealed record BatchImageResult(string Path, DateTimeOffset InspectedAt, InspectionVerdict Verdict, string Detail, double? ElapsedMilliseconds,
    InspectionVerdict? Expected = null)
{
    public string FileName => System.IO.Path.GetFileName(Path);
    public string Status => Verdict.Label();
    public SampleCheck Check => (Expected, Verdict) switch
    {
        (null, _) => SampleCheck.None,
        (InspectionVerdict.Ok, InspectionVerdict.Ok) or (InspectionVerdict.Ng, InspectionVerdict.Ng) => SampleCheck.Correct,
        (InspectionVerdict.Ok, InspectionVerdict.Ng) => SampleCheck.FalseReject,
        (InspectionVerdict.Ng, InspectionVerdict.Ok) => SampleCheck.Missed,
        _ => SampleCheck.Inconclusive
    };
    public string CheckStatus => Check switch
    {
        SampleCheck.Correct => "一致", SampleCheck.FalseReject => "误剔", SampleCheck.Missed => "漏检",
        SampleCheck.Inconclusive => "无有效判定", _ => ""
    };
    public string DisplayDetail => Expected.HasValue ? $"预期 {Expected.Value.Label()} · {CheckStatus}｜{Detail}" : Detail;
}

public sealed record BatchProgress(int Completed, int Total);
public sealed record BatchReport(string Folder, string RecipeName, DateTimeOffset StartedAt, int InputCount,
    bool Canceled, double ElapsedMilliseconds, IReadOnlyList<BatchImageResult> Images, BatchMode Mode)
{
    public int Count(InspectionVerdict verdict) => Images.Count(image => image.Verdict == verdict);
    public int Count(SampleCheck check) => Images.Count(image => image.Check == check);
}

public static class BatchInspection
{
    public const int MaximumFiles = 10_000;

    // 一次只持有一帧；保留每张图的判定，复测时再读取原文件。
    public static BatchReport Run(string folder, Recipe snapshot, IProgress<BatchProgress>? progress = null,
        CancellationToken cancellationToken = default, BatchMode mode = BatchMode.Folder)
    {
        var started = DateTimeOffset.Now;
        var timer = Stopwatch.StartNew();
        folder = Path.GetFullPath(folder);
        string[] Files(string path) => Directory.EnumerateFiles(path).TakeWhile(_ => !cancellationToken.IsCancellationRequested)
            .Where(ImageFiles.IsSupported).Take(MaximumFiles + 1).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var inputs = new List<(string Path, InspectionVerdict? Expected)>();
        if (mode == BatchMode.LabeledSamples)
        {
            foreach (var expected in new[] { InspectionVerdict.Ok, InspectionVerdict.Ng })
            {
                if (cancellationToken.IsCancellationRequested) break;
                string subfolder = Path.Combine(folder, expected.Label());
                if (!Directory.Exists(subfolder)) throw new InvalidOperationException("核验样本需要在所选文件夹下准备 OK 和 NG 两个子目录。");
                var files = Files(subfolder);
                if (files.Length == 0 && !cancellationToken.IsCancellationRequested)
                    throw new InvalidOperationException($"{expected.Label()} 子目录没有支持的图像，请放入已知结果的样本后重试。");
                inputs.AddRange(files.Select(path => (path, (InspectionVerdict?)expected)));
            }
        }
        else inputs.AddRange(Files(folder).Select(path => (path, (InspectionVerdict?)null)));

        if (cancellationToken.IsCancellationRequested)
            return new(folder, snapshot.Name, started, 0, true, timer.Elapsed.TotalMilliseconds, Array.Empty<BatchImageResult>(), mode);
        if (inputs.Count > MaximumFiles) throw new InvalidOperationException($"图像超过 {MaximumFiles} 张，请分成多个批次。");
        var results = new List<BatchImageResult>(inputs.Count);
        using var engine = new VisionEngine();
        progress?.Report(new(0, inputs.Count));
        double lastProgress = 0;
        foreach (var (path, expected) in inputs)
        {
            if (cancellationToken.IsCancellationRequested) break;
            try
            {
                using var image = ImageFiles.Load(path);
                cancellationToken.ThrowIfCancellationRequested();
                var result = engine.Run(image, snapshot, cancellationToken);
                results.Add(new(path, DateTimeOffset.Now, result.Verdict, result.Detail, result.ElapsedMilliseconds, expected));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (Exception ex) { results.Add(new(path, DateTimeOffset.Now, InspectionVerdict.Error, "处理失败：" + ex.Message, null, expected)); }

            if (results.Count == 1 || results.Count == inputs.Count || timer.Elapsed.TotalMilliseconds - lastProgress >= 150)
            {
                progress?.Report(new(results.Count, inputs.Count));
                lastProgress = timer.Elapsed.TotalMilliseconds;
            }
        }
        return new(folder, snapshot.Name, started, inputs.Count, cancellationToken.IsCancellationRequested && results.Count < inputs.Count,
            timer.Elapsed.TotalMilliseconds, results.AsReadOnly(), mode);
    }
}
