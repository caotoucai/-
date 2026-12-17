using OpenCvSharp;
using VisionDebug.Core.Models;

namespace VisionDebug.Core.Cameras;

public sealed record CameraDevice(string ProviderId, string Id, string Name, string Transport)
{
    public override string ToString() => $"{Name}  [{Transport}]";
}

public sealed class CameraParameter : ObservableObject
{
    private double value;
    public string Node { get; init; } = "";
    public string Label { get; init; } = "";
    public string Unit { get; init; } = "";
    public double Min { get; init; }
    public double Max { get; init; }
    public double Increment { get; init; }
    public bool IsInteger { get; init; }
    public bool IsReadOnly { get; init; }
    public IReadOnlyList<CameraChoice> Choices { get; init; } = Array.Empty<CameraChoice>();
    public bool HasChoices => Choices.Count > 0;
    public bool IsNumeric => !HasChoices;
    public bool CanWrite => !IsReadOnly;
    public double Value { get => value; set => Set(ref this.value, value); }
    public string Range => HasChoices ? "仅显示当前相机支持的选项" : $"{Min:G6} ～ {Max:G6} {Unit}" + (Increment > 0 ? $" · 步长 {Increment:G4}" : "");
    public void Validate()
    {
        if (!double.IsFinite(Value) || Value < Min || Value > Max) throw new ArgumentException($"{Label} 必须在 {Range} 内。");
        if (HasChoices && !Choices.Any(c => c.Value == Value)) throw new ArgumentException($"{Label} 的选项不受当前相机支持。");
        if (IsInteger && Math.Abs(Value - Math.Round(Value)) > 1e-6) throw new ArgumentException($"{Label} 必须为整数。");
        if (Increment > 0 && Math.Abs((Value - Min) / Increment - Math.Round((Value - Min) / Increment)) > 1e-5)
            throw new ArgumentException($"{Label} 不符合步长 {Increment}。");
    }
}
public sealed record CameraChoice(double Value, string Name);

public interface ICameraProvider
{
    string Id { get; }
    string Name { get; }
    IReadOnlyList<CameraDevice> Enumerate();
    IIndustrialCamera Create(CameraDevice device);
}

// 每个驱动负责 SDK 细节；相机管理、界面和算法只依赖此接口。
// Capture 返回的 Mat 归调用者所有，不能返回 SDK 随下一帧失效的指针。
public interface IIndustrialCamera : IDisposable
{
    CameraDevice Device { get; }
    bool IsConnected { get; }
    void Connect();
    IReadOnlyList<CameraParameter> ReadParameters();
    void WriteParameter(CameraParameter parameter);
    void SetMode(AcquisitionMode mode);
    void Start();
    void Stop();
    void SoftwareTrigger();
    Mat? Capture(int timeoutMilliseconds);
}
