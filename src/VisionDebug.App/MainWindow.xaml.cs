using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VisionDebug.App.ViewModels;

namespace VisionDebug.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel viewModel;
    private bool closed;
    private bool closing;
    public MainWindow()
    {
        InitializeComponent();
        viewModel = new MainViewModel(Dispatcher); DataContext = viewModel;
        Viewer.RoiDrawn += viewModel.AssignRoi;
        Viewer.PointerInfo += text => PointerText.Text = text;
        Loaded += async (_, _) => await viewModel.InitializeAsync();
        Closing += OnClosing;
    }
    private void Fit_Click(object sender, RoutedEventArgs e) => Viewer.Fit();
    private void ResetOutputPoint_Click(object sender, RoutedEventArgs e)
    {
        if (!viewModel.CanEdit || viewModel.SelectedTool == null) return;
        viewModel.SelectedTool.OutputOffsetX = 0;
        viewModel.SelectedTool.OutputOffsetY = 0;
    }
    private void DrawRoi_Click(object sender, RoutedEventArgs e)
    {
        if (!viewModel.CanEdit || !viewModel.HasImage || !viewModel.HasTool) return;
        Viewer.BeginDraw((string)((Button)sender).Tag); Viewer.Focus();
    }
    private void BatchRows_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement((DataGrid)sender, source) is DataGridRow)
            viewModel.ReviewBatchCommand.Execute(null);
    }
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closed) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        bool shuttingDown = false;
        try
        {
            viewModel.CancelBatch();
            IsEnabled = false;
            while (viewModel.IsBusy) await Task.Delay(30);
            IsEnabled = true;
            if (!await viewModel.ConfirmCloseAsync(this)) return;
            shuttingDown = true; IsEnabled = false;
            await viewModel.ShutdownAsync();
        }
        catch (Exception ex) { viewModel.Log("关闭时清理异常：" + ex.Message); }
        finally
        {
            closing = false;
            if (shuttingDown) { closed = true; Close(); }
            else IsEnabled = true;
        }
    }
}
