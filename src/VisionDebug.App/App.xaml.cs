using System.Windows;

namespace VisionDebug.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        OpenCvSharp.Cv2.SetNumThreads(1);
        base.OnStartup(e);
    }
}
