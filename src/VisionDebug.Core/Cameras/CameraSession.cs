using System.Diagnostics;
using System.Threading.Channels;
using OpenCvSharp;
using VisionDebug.Core.Models;

namespace VisionDebug.Core.Cameras;

public sealed record CameraFrame(Mat Image, double CaptureMilliseconds, long Sequence) : IDisposable
{
    public void Dispose() => Image.Dispose();
}

// SDK 调用串行化；图像队列只保留最新一帧，被替换的 Mat 立即释放。
public sealed class CameraSession : IDisposable
{
    private readonly object sdkGate = new();
    private CancellationTokenSource? cancellation;
    private Task? captureTask;
    private Channel<CameraFrame>? channel;
    private long received, skipped;
    public IIndustrialCamera? Camera { get; private set; }
    public bool IsConnected => Camera?.IsConnected == true;
    public bool IsRunning => captureTask != null;
    public long Received => Interlocked.Read(ref received);
    public long Skipped => Interlocked.Read(ref skipped);
    public ChannelReader<CameraFrame> Frames => channel!.Reader;

    public void Connect(IIndustrialCamera camera)
    {
        lock (sdkGate) { if (Camera != null) throw new InvalidOperationException("请先断开当前相机。"); camera.Connect(); Camera = camera; }
    }
    public IReadOnlyList<CameraParameter> ReadParameters() { lock (sdkGate) return RequireCamera().ReadParameters(); }
    public void ApplyParameters(IEnumerable<CameraParameter> parameters, AcquisitionMode mode)
    {
        lock (sdkGate)
        {
            if (IsRunning) throw new InvalidOperationException("请停止采集后调整参数。");
            var items = parameters.Where(p => !p.IsReadOnly).ToArray();
            foreach (var item in items) item.Validate();
            // 部分 SDK 节点间有依赖，逐项写入；失败后由 UI 重新读回真实值。
            var current = RequireCamera().ReadParameters().ToDictionary(p => p.Node);
            foreach (var item in items)
                if (!current.TryGetValue(item.Node, out var actual) || Math.Abs(actual.Value - item.Value) > 1e-6)
                    RequireCamera().WriteParameter(item);
            RequireCamera().SetMode(mode);
        }
    }
    public Mat? CaptureOnce(AcquisitionMode mode)
    {
        lock (sdkGate)
        {
            if (IsRunning) throw new InvalidOperationException("连续采集期间请使用软件触发按钮。");
            var camera = RequireCamera();
            camera.SetMode(mode); camera.Start();
            try { if (mode == AcquisitionMode.SoftwareTrigger) camera.SoftwareTrigger(); return camera.Capture(1500); }
            finally { camera.Stop(); }
        }
    }
    public void Start(AcquisitionMode mode)
    {
        lock (sdkGate)
        {
            if (IsRunning) return;
            RequireCamera().SetMode(mode); RequireCamera().Start();
            received = skipped = 0;
            channel = Channel.CreateBounded<CameraFrame>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.Wait, SingleWriter = true, SingleReader = false });
            cancellation = new();
            captureTask = Task.Run(() => CaptureLoop(cancellation.Token));
        }
    }
    private void CaptureLoop(CancellationToken token)
    {
        Exception? failure = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var timer = Stopwatch.StartNew();
                Mat? image;
                lock (sdkGate) image = RequireCamera().Capture(200);
                if (image == null) continue;
                var frame = new CameraFrame(image, timer.Elapsed.TotalMilliseconds, Interlocked.Increment(ref received));
                if (!channel!.Writer.TryWrite(frame))
                {
                    if (channel.Reader.TryRead(out var previous)) { previous.Dispose(); Interlocked.Increment(ref skipped); }
                    if (!channel.Writer.TryWrite(frame)) { frame.Dispose(); Interlocked.Increment(ref skipped); }
                }
            }
        }
        catch (Exception ex) { failure = ex; }
        finally { channel!.Writer.TryComplete(failure); }
    }
    public void SoftwareTrigger() { lock (sdkGate) RequireCamera().SoftwareTrigger(); }
    public async Task StopAsync()
    {
        cancellation?.Cancel();
        if (captureTask != null) await captureTask.ConfigureAwait(false);
        lock (sdkGate)
        {
            try { Camera?.Stop(); }
            finally
            {
                captureTask = null; cancellation?.Dispose(); cancellation = null;
                while (channel?.Reader.TryRead(out var frame) == true) frame.Dispose();
            }
        }
    }
    public void Disconnect()
    {
        lock (sdkGate) { if (IsRunning) throw new InvalidOperationException("请先停止采集。"); try { Camera?.Dispose(); } finally { Camera = null; } }
    }
    private IIndustrialCamera RequireCamera() => Camera is { IsConnected: true } ? Camera : throw new InvalidOperationException("请先连接相机。");
    public void Dispose() { try { StopAsync().GetAwaiter().GetResult(); } finally { Disconnect(); } }
}
