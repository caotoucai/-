using System.Reflection;
using System.Runtime.Loader;
using VisionDebug.Camera.Hikvision;
using VisionDebug.Core.Cameras;

namespace VisionDebug.App.Infrastructure;

public sealed class CameraCatalog
{
    public List<ICameraProvider> Providers { get; } = new() { new DemoCameraProvider(), new HikvisionProvider() };
    public List<string> DriverMessages { get; } = new();
    public CameraCatalog()
    {
        // 厂家驱动作为插件部署到 plugins/cameras，各 SDK 的类型不进入主窗口代码。
        string folder = Path.Combine(AppContext.BaseDirectory, "plugins", "cameras");
        if (Directory.Exists(folder)) AssemblyLoadContext.Default.Resolving += (_, name) => {
            string dependency = Path.Combine(folder, name.Name + ".dll");
            return File.Exists(dependency) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(dependency) : null;
        };
        if (Directory.Exists(folder)) foreach (string file in Directory.GetFiles(folder, "*.dll"))
        {
            try
            {
                var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
                foreach (var type in assembly.GetTypes().Where(t => !t.IsAbstract && typeof(ICameraProvider).IsAssignableFrom(t)))
                {
                    if (Activator.CreateInstance(type) is ICameraProvider provider && Providers.All(p => p.Id != provider.Id)) Providers.Add(provider);
                }
            }
            catch (Exception ex) { DriverMessages.Add(Path.GetFileName(file) + "：" + ex.Message); }
        }
        if (Providers.All(p => p.Id != "dahua")) DriverMessages.Add("大华：尚未安装对应 SDK 驱动；需要型号和官方 SDK 完成接入。");
    }
    public (List<CameraDevice> Devices, List<string> Messages) Scan()
    {
        var devices = new List<CameraDevice>(); var messages = new List<string>(DriverMessages);
        foreach (var provider in Providers)
        {
            try { var found = provider.Enumerate(); devices.AddRange(found); messages.Add($"{provider.Name}：发现 {found.Count} 台"); }
            catch (Exception ex) { messages.Add(provider.Name + "：" + ex.Message); }
        }
        return (devices, messages);
    }
    public IIndustrialCamera Create(CameraDevice device) => Providers.Single(p => p.Id == device.ProviderId).Create(device);
}
