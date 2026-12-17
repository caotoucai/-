using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using VisionDebug.Core.Models;

namespace VisionDebug.Core.Services;

public static class RecipeStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    // 同目录临时文件 + 原子替换，保存失败时保留旧配方。
    public static void Save(string path, Recipe recipe)
    {
        recipe.Validate();
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(recipe, JsonOptions));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static Recipe Load(string path)
    {
        if (new FileInfo(path).Length > 64_000_000) throw new InvalidDataException("配方超过 64 MB，无法加载。");
        var recipe = JsonSerializer.Deserialize<Recipe>(File.ReadAllText(path), JsonOptions) ?? throw new InvalidDataException("配方为空。");
        recipe.Validate();
        return recipe;
    }

    // 检测线程使用快照，UI 正在编辑参数时不会影响已开始的检测。
    public static Recipe Snapshot(Recipe recipe) => JsonSerializer.Deserialize<Recipe>(JsonSerializer.SerializeToUtf8Bytes(recipe, JsonOptions), JsonOptions)!;

    public static string Fingerprint(Recipe recipe) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(recipe, JsonOptions)));

    public static VisionTool Duplicate(VisionTool tool)
    {
        var copy = JsonSerializer.Deserialize<VisionTool>(JsonSerializer.SerializeToUtf8Bytes(tool, JsonOptions), JsonOptions)!;
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name += "（副本）";
        return copy;
    }

    internal static void WriteSnapshot(Stream stream, Recipe snapshot) => JsonSerializer.Serialize(stream, snapshot, JsonOptions);
}
