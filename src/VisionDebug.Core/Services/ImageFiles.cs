using OpenCvSharp;

namespace VisionDebug.Core.Services;

public static class ImageFiles
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".bmp", ".jpg", ".jpeg", ".tif", ".tiff" };

    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path));

    // OpenCV 的文件接口可能无法打开 Windows 上带中文的路径；由 .NET 读写，交给 OpenCV 编解码。
    public static Mat Load(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        if (data.Length == 0) throw new InvalidDataException("文件为空。");
        var image = Cv2.ImDecode(data, ImreadModes.Unchanged);
        if (!image.Empty() && image.Depth() == MatType.CV_8U && image.Channels() is 1 or 3 or 4) return image;
        image.Dispose();
        throw new InvalidDataException("图像无法解码，或不是 8 位灰度、BGR、BGRA 图像。");
    }

    public static void SavePng(string path, Mat image) => File.WriteAllBytes(path, image.ImEncode(".png"));
}
