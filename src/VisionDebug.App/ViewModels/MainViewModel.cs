using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenCvSharp;
using VisionDebug.App.Infrastructure;
using VisionDebug.Core.Cameras;
using VisionDebug.Core.Models;
using VisionDebug.Core.Services;
using Rect = OpenCvSharp.Rect;
using Window = System.Windows.Window;

namespace VisionDebug.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly Dispatcher dispatcher;
    private readonly CameraCatalog catalog = new();
    private readonly CameraSession session = new();
    private readonly VisionEngine engine = new();
    private readonly List<AsyncCommand> commands = new();
    private Mat? currentImage;
    private Task? processingTask;
    private Recipe recipe = new();
    private VisionTool? selectedTool;
    private CameraDevice? selectedCamera;
    private BitmapSource? image;
    private bool busy, acquiring, autoInspect;
    private string status = "正在初始化…", imageInfo = "尚无图像", recipePath = "尚未保存", driverStatus = "";
    private string recipeBaseline = "";
    private AcquisitionMode mode;
    private IReadOnlyList<ImageOverlay> overlays = Array.Empty<ImageOverlay>();

    public MainViewModel(Dispatcher dispatcher)
    {
        this.dispatcher = dispatcher;
        recipeBaseline = RecipeStore.Fingerprint(recipe);
        ScanCommand = Command(ScanAsync, () => !IsAcquiring && !IsConnected);
        ConnectCommand = Command(ConnectAsync, () => SelectedCamera != null && !IsConnected);
        DisconnectCommand = Command(DisconnectAsync, () => IsConnected);
        CaptureCommand = Command(CaptureAsync, () => IsConnected && !IsAcquiring);
        StartCommand = Command(StartAsync, () => IsConnected && !IsAcquiring);
        StopCommand = Command(StopAsync, () => IsAcquiring);
        TriggerCommand = Command(() => Task.Run(session.SoftwareTrigger), () => IsAcquiring && Mode == AcquisitionMode.SoftwareTrigger);
        ReadParametersCommand = Command(ReadParametersAsync, () => IsConnected && !IsAcquiring);
        ApplyParametersCommand = Command(ApplyParametersAsync, () => IsConnected && !IsAcquiring);
        ApplyRecipeCameraCommand = Command(ApplyRecipeCameraAsync, () => IsConnected && !IsAcquiring);
        OpenImageCommand = Command(OpenImageAsync, () => !IsAcquiring);
        SaveImageCommand = Command(SaveImageAsync, () => HasImage);
        DemoCommand = Command(LoadDemoAsync, () => !IsAcquiring);
        NewRecipeCommand = Command(NewRecipeAsync, () => !IsAcquiring);
        SaveRecipeCommand = Command(SaveRecipeAsync, () => !IsAcquiring);
        LoadRecipeCommand = Command(LoadRecipeAsync, () => !IsAcquiring);
        RunCommand = Command(RunAsync, () => HasImage && !IsAcquiring);
        BuildTemplateCommand = Command(BuildTemplateAsync, () => HasImage && IsTemplateTool && !IsAcquiring);
        ImportTemplateCommand = Command(ImportTemplateAsync, () => IsTemplateTool && !IsAcquiring);
        AddTemplateCommand = Command(() => AddToolAsync(ToolKind.TemplateMatch), CanAddTool);
        AddLineCommand = Command(() => AddToolAsync(ToolKind.Line), CanAddTool);
        AddGrayCommand = Command(() => AddToolAsync(ToolKind.GrayStatistics), CanAddTool);
        AddBlobCommand = Command(() => AddToolAsync(ToolKind.Blob), CanAddTool);
        DuplicateToolCommand = Command(DuplicateToolAsync, () => SelectedTool != null && CanAddTool());
        RemoveToolCommand = Command(RemoveToolAsync, () => SelectedTool != null && !IsAcquiring);
        MoveUpCommand = Command(() => MoveToolAsync(-1), () => SelectedTool != null && !IsAcquiring && Recipe.Tools.IndexOf(SelectedTool) > 0);
        MoveDownCommand = Command(() => MoveToolAsync(1), () => SelectedTool != null && !IsAcquiring && Recipe.Tools.IndexOf(SelectedTool) < Recipe.Tools.Count - 1);
        BatchCommand = Command(ChooseBatchFolderAsync, () => !IsAcquiring);
        CancelBatchCommand = new AsyncCommand(() => { CancelBatch(); return Task.CompletedTask; }, () => batchCancellation is { IsCancellationRequested: false });
        commands.Add(CancelBatchCommand);
        ReviewBatchCommand = Command(ReviewBatchImageAsync, () => !IsAcquiring && SelectedBatchImage != null);
        ExportBatchCommand = Command(ExportBatchAsync, () => !IsAcquiring && batchReport?.Images.Count > 0);
        ExportEvidenceCommand = Command(ExportEvidenceAsync, () => lastInspection != null && !IsAcquiring);
    }

    public Recipe Recipe { get => recipe; private set { Set(ref recipe, value); OnChanged(nameof(Tools)); } }
    public ObservableCollection<VisionTool> Tools => Recipe.Tools;
    public ObservableCollection<CameraDevice> Cameras { get; } = new();
    public ObservableCollection<CameraParameter> Parameters { get; } = new();
    public ObservableCollection<ResultRow> Results { get; } = new();
    public ObservableCollection<string> Logs { get; } = new();
    public VisionTool? SelectedTool
    {
        get => selectedTool;
        set
        {
            Set(ref selectedTool, value);
            OnChanged(nameof(IsTemplateTool)); OnChanged(nameof(IsLineTool)); OnChanged(nameof(IsGrayTool));
            OnChanged(nameof(IsBlobTool)); OnChanged(nameof(IsRegionTool)); OnChanged(nameof(HasTool)); RaiseCommands();
        }
    }
    public CameraDevice? SelectedCamera { get => selectedCamera; set { Set(ref selectedCamera, value); RaiseCommands(); } }
    public BitmapSource? Image { get => image; private set { Set(ref image, value); OnChanged(nameof(HasImage)); RaiseCommands(); } }
    public IReadOnlyList<ImageOverlay> Overlays { get => overlays; private set => Set(ref overlays, value); }
    public string Status { get => status; private set => Set(ref status, value); }
    public string ImageInfo { get => imageInfo; private set => Set(ref imageInfo, value); }
    public string RecipePath { get => recipePath; private set => Set(ref recipePath, value); }
    public string DriverStatus { get => driverStatus; private set => Set(ref driverStatus, value); }
    public bool IsBusy { get => busy; private set { Set(ref busy, value); StateChanged(); } }
    public bool IsAcquiring { get => acquiring; private set { Set(ref acquiring, value); StateChanged(); } }
    public bool AutoInspect { get => autoInspect; set => Set(ref autoInspect, value); }
    public AcquisitionMode Mode { get => mode; set { if (Set(ref mode, value)) RaiseCommands(); } }
    public bool IsConnected => session.IsConnected;
    public bool HasImage => currentImage != null;
    public bool HasTool => SelectedTool != null;
    public bool IsTemplateTool => SelectedTool?.Kind == ToolKind.TemplateMatch;
    public bool IsLineTool => SelectedTool?.Kind == ToolKind.Line;
    public bool IsGrayTool => SelectedTool?.Kind == ToolKind.GrayStatistics;
    public bool IsBlobTool => SelectedTool?.Kind == ToolKind.Blob;
    public bool IsRegionTool => IsGrayTool || IsBlobTool;
    public bool CanEdit => !IsBusy && !IsAcquiring;
    public bool CanEditCamera => CanEdit && IsConnected;
    public string ConnectionStatus => IsConnected ? "已连接 · " + session.Camera!.Device.Name : "相机未连接";

    public AsyncCommand ScanCommand { get; }
    public AsyncCommand ConnectCommand { get; }
    public AsyncCommand DisconnectCommand { get; }
    public AsyncCommand CaptureCommand { get; }
    public AsyncCommand StartCommand { get; }
    public AsyncCommand StopCommand { get; }
    public AsyncCommand TriggerCommand { get; }
    public AsyncCommand ReadParametersCommand { get; }
    public AsyncCommand ApplyParametersCommand { get; }
    public AsyncCommand ApplyRecipeCameraCommand { get; }
    public AsyncCommand OpenImageCommand { get; }
    public AsyncCommand SaveImageCommand { get; }
    public AsyncCommand DemoCommand { get; }
    public AsyncCommand NewRecipeCommand { get; }
    public AsyncCommand SaveRecipeCommand { get; }
    public AsyncCommand LoadRecipeCommand { get; }
    public AsyncCommand RunCommand { get; }
    public AsyncCommand BuildTemplateCommand { get; }
    public AsyncCommand ImportTemplateCommand { get; }
    public AsyncCommand AddTemplateCommand { get; }
    public AsyncCommand AddLineCommand { get; }
    public AsyncCommand AddGrayCommand { get; }
    public AsyncCommand AddBlobCommand { get; }
    public AsyncCommand DuplicateToolCommand { get; }
    public AsyncCommand RemoveToolCommand { get; }
    public AsyncCommand MoveUpCommand { get; }
    public AsyncCommand MoveDownCommand { get; }

    private AsyncCommand Command(Func<Task> action, Func<bool> canExecute)
    {
        var command = new AsyncCommand(() => PerformAsync(action), () => !IsBusy && canExecute());
        commands.Add(command); return command;
    }
    private async Task PerformAsync(Func<Task> action)
    {
        IsBusy = true;
        try { await action(); }
        catch (Exception ex) { Log("错误：" + ex.Message); }
        finally { IsBusy = false; }
    }
    private void RaiseCommands() { foreach (var command in commands) command.Raise(); }
    private void StateChanged()
    {
        OnChanged(nameof(CanEdit)); OnChanged(nameof(CanEditCamera)); OnChanged(nameof(IsConnected)); OnChanged(nameof(ConnectionStatus)); RaiseCommands();
    }
    public void Log(string message)
    {
        Status = message;
        Logs.Insert(0, $"{DateTime.Now:HH:mm:ss}  {message}");
        while (Logs.Count > 200) Logs.RemoveAt(Logs.Count - 1);
    }
    public async Task InitializeAsync() => await PerformAsync(async () => { await LoadDemoAsync(checkEdits: false); await ScanAsync(); });

    private async Task ScanAsync()
    {
        var result = await Task.Run(catalog.Scan);
        Cameras.Clear(); foreach (var camera in result.Devices) Cameras.Add(camera);
        SelectedCamera = Cameras.FirstOrDefault(c => c.ProviderId == Recipe.Camera.ProviderId && c.Id == Recipe.Camera.DeviceId) ?? Cameras.FirstOrDefault();
        DriverStatus = string.Join(Environment.NewLine, result.Messages);
        Log($"扫描完成：{Cameras.Count} 台设备。驱动状态见相机面板。");
    }
    private async Task ConnectAsync()
    {
        var selected = SelectedCamera!;
        await Task.Run(() => {
            var camera = catalog.Create(selected);
            try { session.Connect(camera); } catch { camera.Dispose(); throw; }
        });
        StateChanged();
        await ReadParametersAsync();
        Log("已连接 " + selected.Name + "；配方参数需点击“应用配方到相机”后才会写入。");
    }
    private async Task DisconnectAsync() { await StopAsync(); await Task.Run(session.Disconnect); Parameters.Clear(); StateChanged(); Log("相机已断开。"); }
    private async Task ReadParametersAsync()
    {
        var values = await Task.Run(session.ReadParameters);
        Parameters.Clear(); foreach (var parameter in values) Parameters.Add(parameter);
        Log("已读取相机实际参数。");
    }
    private async Task ApplyParametersAsync()
    {
        var values = Parameters.ToArray(); var selectedMode = Mode;
        try { await Task.Run(() => session.ApplyParameters(values, selectedMode)); }
        finally { await ReadParametersAsync(); }
        RememberCamera(); Log("相机参数已应用并读回校验。");
    }
    private async Task ApplyRecipeCameraAsync()
    {
        if (session.Camera!.Device.ProviderId != Recipe.Camera.ProviderId || session.Camera.Device.Id != Recipe.Camera.DeviceId)
            throw new InvalidOperationException("当前相机与配方保存的型号/序列号不一致，未应用参数。");
        var actual = await Task.Run(session.ReadParameters);
        var selected = actual.Where(p => !p.IsReadOnly && Recipe.Camera.Parameters.ContainsKey(p.Node)).ToArray();
        foreach (var parameter in selected) parameter.Value = Recipe.Camera.Parameters[parameter.Node];
        var unavailable = Recipe.Camera.Parameters.Keys.Except(actual.Select(p => p.Node)).ToArray();
        Mode = Recipe.Camera.Mode;
        try { await Task.Run(() => session.ApplyParameters(selected, Mode)); }
        finally { await ReadParametersAsync(); }
        Log("配方相机参数已应用。" + (unavailable.Length > 0 ? "当前相机不支持：" + string.Join("、", unavailable) : ""));
    }
    private void RememberCamera()
    {
        if (!IsConnected) return;
        Recipe.Camera = new CameraRecipe { ProviderId = session.Camera!.Device.ProviderId, DeviceId = session.Camera.Device.Id, Mode = Mode,
            Parameters = Parameters.Where(p => !p.IsReadOnly).ToDictionary(p => p.Node, p => p.Value) };
    }
    private async Task CaptureAsync()
    {
        var timer = Stopwatch.StartNew();
        var frame = await Task.Run(() => session.CaptureOnce(Mode));
        if (frame == null) { Log("取图超时；请检查触发模式和外部触发信号。"); return; }
        ReplaceImage(frame, OwnedBitmap(frame), session.Camera!.Device.Name + " · 单张拍照"); ClearInspection();
        Log($"单张采集完成 · {timer.Elapsed.TotalMilliseconds:F1} ms");
        if (AutoInspect) await RunAsync();
    }
    private async Task StartAsync()
    {
        var snapshot = CurrentSnapshot();
        if (AutoInspect) await Task.Run(() => engine.Prepare(snapshot));
        await Task.Run(() => session.Start(Mode));
        IsAcquiring = true;
        processingTask = ProcessFramesAsync(snapshot, session.Camera!.Device.Name);
        Log(Mode == AcquisitionMode.ExternalLine0 ? "采集已启动，等待外部 Line0 信号。" : "连续采集已启动；处理最新帧。");
    }
    private async Task ProcessFramesAsync(Recipe snapshot, string cameraName)
    {
        try
        {
            await foreach (var frame in session.Frames.ReadAllAsync())
            {
                using (frame)
                {
                    bool inspect = AutoInspect;
                    var work = await Task.Run(() => {
                        var result = inspect ? engine.Run(frame.Image, snapshot) : null;
                        return (Result: result, Bitmap: ToBitmap(frame.Image));
                    });
                    ReplaceImage(frame.Image.Clone(), work.Bitmap, $"{cameraName} · 帧 #{frame.Sequence}");
                    if (work.Result != null) Present(work.Result, snapshot); else ClearInspection();
                    Status = $"帧 #{frame.Sequence} · 采集 {frame.CaptureMilliseconds:F1} ms · 算法 {work.Result?.ElapsedMilliseconds ?? 0:F1} ms · 跳过旧帧 {session.Skipped}";
                }
            }
        }
        catch (Exception ex)
        {
            Log("采集已中断：" + ex.Message);
            try { await session.StopAsync(); }
            catch (Exception stopError) { Log("停止相机时异常：" + stopError.Message); }
            finally { IsAcquiring = false; }
        }
    }
    private async Task StopAsync()
    {
        await session.StopAsync();
        if (processingTask != null) { await processingTask; processingTask = null; }
        IsAcquiring = false;
        Log("采集已停止。");
    }

    private async Task OpenImageAsync()
    {
        var dialog = new OpenFileDialog { Filter = "图像文件|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff|所有文件|*.*" };
        if (dialog.ShowDialog() != true) return;
        var work = await Task.Run(() => { var pixels = ImageFiles.Load(dialog.FileName); return (Pixels: pixels, Bitmap: OwnedBitmap(pixels)); });
        ReplaceImage(work.Pixels, work.Bitmap, dialog.FileName, Path.GetFileName(dialog.FileName));
        ClearInspection(); Log("已打开 " + Path.GetFileName(dialog.FileName));
    }
    private async Task SaveImageAsync()
    {
        var dialog = new SaveFileDialog { Filter = "PNG 图像|*.png", FileName = "capture.png" };
        if (dialog.ShowDialog() != true) return;
        using var pixels = currentImage!.Clone();
        await Task.Run(() => ImageFiles.SavePng(dialog.FileName, pixels)); Log("原始图像已保存（不包含叠加标记）。");
    }
    private Task LoadDemoAsync() => LoadDemoAsync(checkEdits: true);
    private async Task LoadDemoAsync(bool checkEdits)
    {
        if (checkEdits && !await ConfirmRecipeChangeAsync()) return;
        var demo = DemoImages.Recipe();
        var work = await Task.Run(() => { engine.Prepare(demo); var pixels = DemoImages.Scene(); return (Pixels: pixels, Bitmap: OwnedBitmap(pixels)); });
        SetRecipe(demo, "演示配方 · 尚未保存");
        ReplaceImage(work.Pixels, work.Bitmap, "内置演示图");
        Log("演示图已加载：3 个零件、两条直线及区域检测示例。点击“运行一次”查看判定。");
    }
    private async Task NewRecipeAsync()
    {
        if (!await ConfirmRecipeChangeAsync()) return;
        SetRecipe(new(), "尚未保存");
        Log("已新建配方，点击左侧添加视觉工具。");
    }
    private void SetRecipe(Recipe value, string path)
    {
        Recipe = value; Mode = value.Camera.Mode; SelectedTool = Recipe.Tools.FirstOrDefault(); RecipePath = path;
        recipeBaseline = RecipeStore.Fingerprint(value);
        ClearInspection();
    }
    private async Task SaveRecipeAsync() => await SaveEditedRecipeAsync();
    private async Task<bool> SaveEditedRecipeAsync(Window? owner = null)
    {
        var dialog = new SaveFileDialog { Filter = "视觉配方|*.vision.json", FileName = SuggestedName(Recipe.Name, "配方") + ".vision.json", DefaultExt = ".vision.json" };
        if ((owner == null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) != true) return false;
        // 从硬件读回当前值，避免把尚未应用的编辑值当成真实相机设置保存。
        if (IsConnected) { await ReadParametersAsync(); RememberCamera(); }
        var snapshot = CurrentSnapshot();
        await Task.Run(() => RecipeStore.Save(dialog.FileName, snapshot));
        Recipe.Camera.Mode = snapshot.Camera.Mode;
        recipeBaseline = RecipeStore.Fingerprint(snapshot);
        RecipePath = dialog.FileName; Log("配方已保存。"); return true;
    }
    internal bool HasRecipeEdits()
    {
        try { return Mode != Recipe.Camera.Mode || RecipeStore.Fingerprint(Recipe) != recipeBaseline; }
        catch (ArgumentException) { return true; }
    }
    internal async Task<bool> ConfirmCloseAsync(Window owner)
    {
        bool proceed = false;
        await PerformAsync(async () => proceed = await ConfirmRecipeChangeAsync(owner));
        return proceed;
    }
    private async Task<bool> ConfirmRecipeChangeAsync(Window? owner = null)
    {
        if (!HasRecipeEdits()) return true;
        const string prompt = "当前配方有未保存的修改。是否保存后继续？";
        owner ??= Application.Current?.MainWindow;
        var choice = owner == null
            ? MessageBox.Show(prompt, "未保存的配方", MessageBoxButton.YesNoCancel, MessageBoxImage.Question)
            : MessageBox.Show(owner, prompt, "未保存的配方", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (choice != MessageBoxResult.Yes) return choice == MessageBoxResult.No;
        if (IsAcquiring) await StopAsync();
        return await SaveEditedRecipeAsync(owner);
    }
    private async Task LoadRecipeAsync()
    {
        var dialog = new OpenFileDialog { Filter = "视觉配方|*.vision.json;*.json" };
        if (dialog.ShowDialog() != true) return;
        if (!await ConfirmRecipeChangeAsync()) return;
        var loaded = await Task.Run(() => RecipeStore.Load(dialog.FileName));
        // 先用临时执行器校验模板；失败时不替换当前界面配方。
        await Task.Run(() => { using var verifier = new VisionEngine(); verifier.Prepare(loaded); });
        SetRecipe(loaded, dialog.FileName);
        SelectedCamera = Cameras.FirstOrDefault(c => c.ProviderId == Recipe.Camera.ProviderId && c.Id == Recipe.Camera.DeviceId) ?? SelectedCamera;
        Log("配方已加载；不会自动连接相机或写入参数，请在相机面板应用。");
    }
    private async Task RunAsync()
    {
        using var pixels = currentImage!.Clone(); var snapshot = CurrentSnapshot();
        var result = await Task.Run(() => engine.Run(pixels, snapshot));
        Present(result, snapshot); OutputTab = 0;
        Log($"检测完成：{result.Verdict.Label()} · {result.ElapsedMilliseconds:F2} ms");
    }
    private Recipe CurrentSnapshot()
    {
        var snapshot = RecipeStore.Snapshot(Recipe);
        snapshot.Camera.Mode = Mode;
        return snapshot;
    }
    private async Task BuildTemplateAsync()
    {
        var tool = SelectedTool!;
        using var pixels = currentImage!.Clone();
        var roi = tool.TemplateRoi.ToRect();
        byte[] png = await Task.Run(() => {
            using var template = IndustrialVision.VisionTemplate.Create(pixels, roi, tool.TemplateSettings);
            using var crop = new Mat(pixels, roi); return crop.ImEncode(".png");
        });
        tool.TemplatePng = png; tool.NotifyTemplateChanged();
        var snapshot = RecipeStore.Snapshot(Recipe);
        await Task.Run(() => engine.Prepare(snapshot));
        Log("模板已建立；当前基准姿态定义为 0°。");
    }
    private async Task ImportTemplateAsync()
    {
        var dialog = new OpenFileDialog { Filter = "模板图像|*.png;*.bmp;*.jpg;*.tif" };
        if (dialog.ShowDialog() != true) return;
        var tool = SelectedTool!;
        byte[] png = await Task.Run(() => {
            using var pixels = ImageFiles.Load(dialog.FileName);
            using var template = IndustrialVision.VisionTemplate.Create(pixels, new Rect(0, 0, pixels.Width, pixels.Height), tool.TemplateSettings);
            return pixels.ImEncode(".png");
        });
        tool.TemplatePng = png; tool.NotifyTemplateChanged();
        var snapshot = RecipeStore.Snapshot(Recipe); await Task.Run(() => engine.Prepare(snapshot)); Log("模板图像已导入。");
    }
    private Task AddToolAsync(ToolKind kind)
    {
        int index = 1;
        string label = VisionTool.LabelFor(kind);
        while (Tools.Any(t => t.Name == $"{label} {index}")) index++;
        var tool = new VisionTool { Kind = kind, Name = $"{label} {index}" };
        if (kind == ToolKind.GrayStatistics) tool.Decision.Minimum = 0;
        if (HasImage) { tool.Roi.Width = Math.Min(400, currentImage!.Width); tool.Roi.Height = Math.Min(300, currentImage.Height); }
        Tools.Add(tool); SelectedTool = tool; Log("已添加 " + tool.Name); return Task.CompletedTask;
    }
    private bool CanAddTool() => !IsAcquiring && Tools.Count < 100;
    private Task DuplicateToolAsync()
    {
        var copy = RecipeStore.Duplicate(SelectedTool!);
        Tools.Insert(Tools.IndexOf(SelectedTool!) + 1, copy); SelectedTool = copy;
        Log("已复制工具及其 ROI、参数和判定规则。"); return Task.CompletedTask;
    }
    private Task RemoveToolAsync() { if (SelectedTool != null) Tools.Remove(SelectedTool); SelectedTool = Tools.FirstOrDefault(); ClearInspection(); return Task.CompletedTask; }
    private Task MoveToolAsync(int delta) { int index = Tools.IndexOf(SelectedTool!); Tools.Move(index, index + delta); RaiseCommands(); return Task.CompletedTask; }

    public void AssignRoi(string target, Rect roi)
    {
        if (!CanEdit || SelectedTool == null) return;
        var selected = target == "模板" ? SelectedTool.TemplateRoi : target == "第二条线" ? SelectedTool.SecondRoi : SelectedTool.Roi;
        selected.Assign(roi); OnChanged(nameof(SelectedTool)); Log($"{target} ROI：X={roi.X} Y={roi.Y} W={roi.Width} H={roi.Height}");
    }
    private void ReplaceImage(Mat pixels, BitmapSource bitmap, string source, string? shortSource = null)
    {
        currentImage?.Dispose(); currentImage = pixels; Image = bitmap; ImageSource = source;
        ImageInfo = $"{shortSource ?? source} · {pixels.Width} × {pixels.Height} · {(pixels.Channels() == 1 ? "Gray8" : "彩色8位")}";
    }
    private static BitmapSource OwnedBitmap(Mat pixels)
    {
        try { return ToBitmap(pixels); }
        catch { pixels.Dispose(); throw; }
    }
    private static BitmapSource ToBitmap(Mat pixels)
    {
        PixelFormat format = pixels.Channels() switch { 1 => PixelFormats.Gray8, 3 => PixelFormats.Bgr24, _ => PixelFormats.Bgra32 };
        var bitmap = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, format, null, pixels.Data, checked((int)(pixels.Step() * pixels.Height)), (int)pixels.Step());
        bitmap.Freeze(); return bitmap;
    }
    public async Task ShutdownAsync()
    {
        try { await StopAsync(); }
        finally
        {
            try { await Task.Run(session.Disconnect); }
            finally { engine.Dispose(); currentImage?.Dispose(); currentImage = null; }
        }
    }
}
