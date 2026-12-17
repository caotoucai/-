using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VisionDebug.App;
using VisionDebug.App.ViewModels;
using VisionDebug.Camera.Hikvision;
using VisionDebug.Core.Cameras;
using VisionDebug.Core.Models;
using VisionDebug.Core.Services;

internal static partial class Program
{
    private static int passed;
    private static void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); passed++; Console.WriteLine("PASS: " + name); }
    [STAThread]
    private static int Main(string[] args)
    {
        string output = Path.GetFullPath(args.Length == 0 ? "artifacts/wpf-smoke" : args[0]); Directory.CreateDirectory(output);
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var task = RunAsync(output);
        task.ContinueWith(_ => dispatcher.BeginInvokeShutdown(DispatcherPriority.Background), TaskScheduler.Default);
        Dispatcher.Run();
        try { task.GetAwaiter().GetResult(); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    private static async Task RunAsync(string output)
    {
        OpenCvSharp.Cv2.SetNumThreads(1);
        var recipe = DemoImages.Recipe();
        recipe.Camera.Parameters["ExposureTime"] = 12000;
        recipe.Camera.Mode = AcquisitionMode.SoftwareTrigger;
        string path = Path.Combine(output, "demo.vision.json"); RecipeStore.Save(path, recipe);
        var restored = RecipeStore.Load(path);
        Check(restored.Tools.Count == 4 && restored.Tools[0].TemplatePng!.SequenceEqual(recipe.Tools[0].TemplatePng!) && restored.Tools[1].SecondRoi.X == 1770 && restored.Camera.Mode == AcquisitionMode.SoftwareTrigger &&
            restored.Tools[0].Decision.Maximum == 3 && restored.Tools[3].Kind == ToolKind.Blob && restored.Tools[3].Blob.Threshold == 180,
            "portable recipe round trip includes new settings");
        var snapshot = RecipeStore.Snapshot(restored); snapshot.Tools[0].Roi.X = 555;
        Check(restored.Tools[0].Roi.X == 0, "recipe snapshots are independent");
        var customRecipe = RecipeStore.Snapshot(restored);
        customRecipe.Tools[0].OutputOffsetX = 25;
        customRecipe.Tools[0].OutputOffsetY = -15;
        string customPath = Path.Combine(output, "custom-output.vision.json"); RecipeStore.Save(customPath, customRecipe);
        var customRestored = RecipeStore.Load(customPath);
        Check(customRestored.Tools[0].OutputOffsetX == 25 && customRestored.Tools[0].OutputOffsetY == -15 && restored.Tools[0].OutputOffsetX == 0, "selected output point recipe persistence and snapshot independence");
        byte[] previous = File.ReadAllBytes(path);
        restored.Tools[0].Roi.Width = -1;
        bool rejected = false; try { RecipeStore.Save(path, restored); } catch (ArgumentException) { rejected = true; }
        Check(rejected && File.ReadAllBytes(path).SequenceEqual(previous), "invalid save preserves existing recipe");
        restored = RecipeStore.Load(path);
        using (var engine = new VisionEngine())
        using (var scene = DemoImages.Scene())
        {
            engine.Prepare(restored);
            var result = engine.Run(scene, restored);
            Check(result.Verdict == InspectionVerdict.Ok && result.Rows.Count(r => r.Result == "匹配") == 3 && result.Rows.Any(r => r.Result == "交点") &&
                result.Outcomes.All(o => o.Verdict == InspectionVerdict.Ok), "demo matches three targets, finds an intersection and passes four rules");
            var customResult = engine.Run(scene, customRestored);
            var originalRows = result.Rows.Where(r => r.Result == "匹配").ToArray();
            var customRows = customResult.Rows.Where(r => r.Result == "匹配").ToArray();
            Check(customRows.Length == 3 && customRows.Zip(originalRows).All(pair => {
                double angle = double.Parse(pair.First.Angle.TrimEnd('°')) * Math.PI / 180;
                double x = double.Parse(pair.Second.X) + 25 * Math.Cos(angle) - 15 * Math.Sin(angle);
                double y = double.Parse(pair.Second.Y) - 25 * Math.Sin(angle) - 15 * Math.Cos(angle);
                return Math.Abs(double.Parse(pair.First.X) - x) < .02 && Math.Abs(double.Parse(pair.First.Y) - y) < .02 && pair.First.Angle == pair.Second.Angle;
            }) && customResult.Overlays.Count(o => o.Label.StartsWith("输出 #")) == 3, "result table and output markers use transformed X Y ANGLE");
            restored.Tools[0].Enabled = false;
            Check(engine.Run(scene, restored).Outcomes.All(o => o.ToolId != restored.Tools[0].Id), "unchecked tool is not executed");
        }
        TestMeasurements(output);
        string samples = await Task.Run(() => TestBatch(output, recipe));
        var provider = new DemoCameraProvider();
        using (var session = new CameraSession())
        {
            session.Connect(provider.Create(provider.Enumerate()[0]));
            Check(session.IsConnected && session.ReadParameters().Count == 5, "demo camera connection and parameter discovery");
            var parameters = session.ReadParameters(); var exposure = parameters.Single(p => p.Node == "ExposureTime");
            exposure.Value = 5000; session.ApplyParameters(new[] { exposure }, AcquisitionMode.SoftwareTrigger);
            using var dark = session.CaptureOnce(AcquisitionMode.SoftwareTrigger);
            exposure.Value = 10000; session.ApplyParameters(new[] { exposure }, AcquisitionMode.Continuous);
            using var normal = session.CaptureOnce(AcquisitionMode.Continuous);
            Check(dark != null && normal != null && OpenCvSharp.Cv2.Mean(normal).Val0 > OpenCvSharp.Cv2.Mean(dark).Val0 * 1.8, "exposure changes captured image");
            session.Start(AcquisitionMode.SoftwareTrigger);
            await Task.Delay(150);
            Check(!session.Frames.TryRead(out _), "software trigger does not produce unsolicited frames");
            session.SoftwareTrigger();
            using (var frame = await session.Frames.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3))) Check(frame.Image.Width == 2448, "software trigger returns full 5MP frame");
            await session.StopAsync();
            session.Start(AcquisitionMode.Continuous); await Task.Delay(350);
            Check(session.Skipped > 0, "latest-frame queue discards old frames");
            await session.StopAsync(); session.Disconnect(); Check(!session.IsConnected && !session.IsRunning, "stop and disconnect release camera");
        }
        try { var devices = new HikvisionProvider().Enumerate(); Console.WriteLine($"Hikvision SDK scan: {devices.Count} device(s)"); }
        catch (Exception ex) { Console.WriteLine("Hikvision hardware check unavailable: " + ex.Message); }

        var app = new VisionDebug.App.App(); app.InitializeComponent();
        var listener = new BindingListener(); PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        var window = new MainWindow(); var vm = (MainViewModel)window.DataContext;
        await vm.InitializeAsync();
        var root = (FrameworkElement)window.Content;
        Render(root, Path.Combine(output, "main-window.png"), 1480, 880);
        vm.RunCommand.Execute(null); await WaitIdleAsync(vm);
        Check(vm.InspectionStatus == "OK" && vm.Results.Count(r => r.Result == "匹配") == 3 && vm.Results.Any(r => r.Result == "交点"), "WPF run command, judgment and results binding");
        Render(root, Path.Combine(output, "inspection.png"), 1480, 880);
        var pointEditor = new VisionDebug.App.Controls.TemplatePointEditor { Tool = vm.SelectedTool };
        using (var templatePixels = OpenCvSharp.Cv2.ImDecode(vm.SelectedTool!.TemplatePng!, OpenCvSharp.ImreadModes.Grayscale))
        {
            pointEditor.SelectTemplatePoint(10, 20);
            Check(vm.SelectedTool.OutputOffsetX == 10 - (templatePixels.Width - 1) / 2.0 && vm.SelectedTool.OutputOffsetY == 20 - (templatePixels.Height - 1) / 2.0, "template preview selection converts pixel to center offset");
            vm.SelectedTool.NotifyTemplateChanged();
            pointEditor.SelectTemplatePoint((templatePixels.Width - 1) / 2.0, (templatePixels.Height - 1) / 2.0);
            Check(vm.SelectedTool.OutputOffsetX == 0 && vm.SelectedTool.OutputOffsetY == 0, "template preview refresh and center reset");
        }
        vm.SelectedTool.OutputOffsetX = 25; vm.SelectedTool.OutputOffsetY = -15;
        vm.RunCommand.Execute(null); await WaitIdleAsync(vm);
        Render(root, Path.Combine(output, "custom-output.png"), 1480, 880);
        Check(vm.Results.Count(r => r.Result == "匹配") == 3 && vm.Overlays.Count(o => o.Label.StartsWith("输出 #")) == 3, "WPF custom output detection");
        vm.SelectedTool.OutputOffsetX = 0; vm.SelectedTool.OutputOffsetY = 0;
        pointEditor.Tool = null;
        vm.SelectedTool = vm.Tools[1];
        Render(root, Path.Combine(output, "line-settings.png"), 1480, 880);
        await TestInspectionUiAsync(output, samples, window, vm, root);
        vm.ConnectCommand.Execute(null); await WaitIdleAsync(vm);
        Check(vm.IsConnected && vm.Parameters.Count == 5, "WPF camera connection and parameter panel");
        var enumParameter = new CameraParameter { Node = "TestChoice", Label = "枚举参数测试", Min = 0, Max = 7, Value = 7, Choices = new[] { new CameraChoice(0, "关闭"), new CameraChoice(7, "软件") } };
        enumParameter.Validate(); enumParameter.Value = 3;
        bool invalidChoice = false; try { enumParameter.Validate(); } catch (ArgumentException) { invalidChoice = true; }
        Check(invalidChoice, "unsupported camera enum choice rejected");
        enumParameter.Value = 7; vm.Parameters.Add(enumParameter);
        var tabs = (TabControl)window.FindName("SettingsTabs"); tabs.SelectedIndex = 2;
        Render(root, Path.Combine(output, "camera-settings.png"), 1480, 880);
        vm.Parameters.Remove(enumParameter);
        vm.AutoInspect = true; vm.StartCommand.Execute(null); await WaitIdleAsync(vm); await Task.Delay(600);
        Check(vm.IsAcquiring && vm.Results.Count > 0, "WPF continuous acquisition and inspection");
        vm.StopCommand.Execute(null); await WaitIdleAsync(vm);
        Check(!vm.IsAcquiring, "WPF stop command finishes without deadlock");
        tabs.SelectedIndex = 0; vm.SelectedTool = vm.Tools[0];
        Render(root, Path.Combine(output, "compact-window.png"), 1150, 680);
        Check(listener.Errors.Count == 0, "no WPF binding errors");
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(true, "window closing completes asynchronous resource cleanup");
        File.WriteAllText(Path.Combine(output, "report.json"), JsonSerializer.Serialize(new { Passed = passed, BindingErrors = listener.Errors, Hardware = "SDK enumeration only; no physical camera capture validated", Screenshots = Directory.GetFiles(output, "*.png").Select(Path.GetFileName).Order() }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Completed {passed} checks.");
    }
    private static async Task WaitIdleAsync(MainViewModel vm)
    {
        var timer = Stopwatch.StartNew();
        while (vm.IsBusy) { if (timer.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("UI command timed out."); await Task.Delay(25); }
    }
    private static void Render(FrameworkElement root, string path, int width, int height)
    {
        root.Measure(new Size(width, height)); root.Arrange(new Rect(0, 0, width, height)); root.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(root);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = File.Create(path); encoder.Save(stream);
    }
    private sealed class BindingListener : TraceListener
    {
        public List<string> Errors { get; } = new();
        public override void Write(string? message) { if (message?.Contains("Error:") == true) Errors.Add(message); }
        public override void WriteLine(string? message) => Write(message);
    }
}
