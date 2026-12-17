using OpenCvSharp;
using VisionDebug.Core.Models;
using VisionDebug.Core.Services;

namespace VisionDebug.Core.Cameras;

public sealed class DemoCameraProvider : ICameraProvider
{
    public string Id => "demo";
    public string Name => "演示相机";
    public IReadOnlyList<CameraDevice> Enumerate() => new[] { new CameraDevice(Id, "demo-5mp", "演示相机 · 500万黑白", "模拟") };
    public IIndustrialCamera Create(CameraDevice device) => new DemoCamera(device);
}

public sealed class DemoCamera(CameraDevice device) : IIndustrialCamera
{
    private Mat? original;
    private bool started, triggered;
    private AcquisitionMode mode;
    private readonly Dictionary<string, double> values = new() { ["ExposureTime"] = 10000, ["Gain"] = 0, ["AcquisitionFrameRate"] = 15 };
    public CameraDevice Device => device;
    public bool IsConnected => original != null;
    public void Connect() => original ??= DemoImages.Scene();
    public IReadOnlyList<CameraParameter> ReadParameters() => new[] {
        Parameter("ExposureTime", "曝光时间", 100, 100000, "μs"),
        Parameter("Gain", "增益", 0, 24, "dB"),
        Parameter("AcquisitionFrameRate", "帧率", 1, 60, "fps"),
        new CameraParameter { Node = "Width", Label = "图像宽度", Min = 2448, Max = 2448, Value = 2448, Unit = "px", IsReadOnly = true, IsInteger = true },
        new CameraParameter { Node = "Height", Label = "图像高度", Min = 2048, Max = 2048, Value = 2048, Unit = "px", IsReadOnly = true, IsInteger = true }
    };
    private CameraParameter Parameter(string node, string label, double min, double max, string unit) => new() { Node = node, Label = label, Min = min, Max = max, Value = values[node], Unit = unit };
    public void WriteParameter(CameraParameter p) { p.Validate(); if (!p.IsReadOnly) values[p.Node] = p.Value; }
    public void SetMode(AcquisitionMode value) { mode = value; triggered = false; }
    public void Start() { if (!IsConnected) throw new InvalidOperationException("相机未连接。"); started = true; }
    public void Stop() => started = false;
    public void SoftwareTrigger() { if (mode != AcquisitionMode.SoftwareTrigger) throw new InvalidOperationException("当前不是软件触发模式。"); triggered = true; }
    public Mat? Capture(int timeoutMilliseconds)
    {
        if (!started) throw new InvalidOperationException("尚未开始采集。");
        if (mode == AcquisitionMode.ExternalLine0 || (mode == AcquisitionMode.SoftwareTrigger && !triggered))
        { Thread.Sleep(Math.Min(timeoutMilliseconds, 50)); return null; }
        triggered = false;
        Thread.Sleep((int)(1000 / values["AcquisitionFrameRate"]));
        var frame = new Mat();
        original!.ConvertTo(frame, MatType.CV_8UC1, Math.Pow(10, values["Gain"] / 20) * values["ExposureTime"] / 10000);
        return frame;
    }
    public void Dispose() { Stop(); original?.Dispose(); original = null; }
}
