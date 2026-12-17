using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using VisionDebug.Core.Models;

namespace VisionDebug.Core.Services;

public sealed record InspectionRecord(DateTimeOffset InspectedAt, string Source, Recipe Recipe, InspectionResult Result);

public static class InspectionArchive
{
    private static readonly Encoding CsvEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
    private static readonly JsonSerializerOptions RecordOptions = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static void WriteBatchCsv(string path, BatchReport report) => WriteFile(path, stream =>
    {
        using var writer = new StreamWriter(stream, CsvEncoding, leaveOpen: true);
        Row(writer, "文件名", "结论", "预期结论", "样本核验", "说明", "算法耗时（ms）", "检测时间", "配方", "源文件路径");
        foreach (var item in report.Images)
            Row(writer, Safe(item.FileName), item.Status, item.Expected?.Label(), item.CheckStatus, Safe(item.Detail), item.ElapsedMilliseconds?.ToString("F2", CultureInfo.InvariantCulture),
                item.InspectedAt.ToString("O"), Safe(report.RecipeName), Safe(item.Path));
    });

    public static void WriteEvidence(string path, InspectionRecord record, byte[] originalPng, byte[] annotatedPng) => WriteFile(path, stream =>
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        // PNG 已经压缩，避免对大图做二次压缩。
        using (var entry = zip.CreateEntry("original.png", CompressionLevel.NoCompression).Open()) entry.Write(originalPng);
        using (var entry = zip.CreateEntry("annotated.png", CompressionLevel.NoCompression).Open()) entry.Write(annotatedPng);
        using (var entry = zip.CreateEntry("inspection.json").Open())
            JsonSerializer.Serialize(entry, new
            {
                Version = 1, record.InspectedAt, record.Source, RecipeName = record.Recipe.Name,
                record.Result.Verdict, record.Result.Detail, record.Result.ElapsedMilliseconds, Tools = record.Result.Outcomes
            }, RecordOptions);
        using (var entry = zip.CreateEntry("recipe.vision.json").Open()) RecipeStore.WriteSnapshot(entry, record.Recipe);
        using (var writer = new StreamWriter(zip.CreateEntry("results.csv").Open(), CsvEncoding))
        {
            Row(writer, "工具", "判定", "结果", "X", "Y", "角度", "相似度", "算法耗时（ms）");
            foreach (var row in record.Result.Rows)
                Row(writer, Safe(row.Tool), row.Decision, Safe(row.Result), row.X, row.Y, row.Angle, row.Similarity, row.Time);
        }
    });

    private static void Row(TextWriter writer, params string?[] cells) => writer.WriteLine(string.Join(',', cells.Select(cell =>
        "\"" + (cell ?? "").Replace("\"", "\"\"", StringComparison.Ordinal) + "\"")));

    // 用户命名的工具、配方和文件名应被表格程序作为普通文本读取。
    private static string Safe(string value) => value.TrimStart() is { Length: > 0 } text && text[0] is '=' or '+' or '-' or '@' ? "'" + value : value;

    private static void WriteFile(string path, Action<Stream> write)
    {
        path = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) write(stream);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
