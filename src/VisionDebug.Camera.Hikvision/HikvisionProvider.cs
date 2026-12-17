using VisionDebug.Core.Cameras;
using VisionDebug.Core.Models;
#if HIKVISION_SDK
using System.Runtime.InteropServices;
using MvCamCtrl.NET;
using OpenCvSharp;
#endif

namespace VisionDebug.Camera.Hikvision;

public sealed class HikvisionProvider : ICameraProvider
{
    public string Id => "hikvision";
    public string Name => "海康 MVS · GigE / USB3";
#if HIKVISION_SDK
    private readonly Dictionary<string, MyCamera.MV_CC_DEVICE_INFO> devices = new();
    private bool initialized;
    public IReadOnlyList<CameraDevice> Enumerate()
    {
        EnsureRuntime();
        if (!initialized) { Check(MyCamera.MV_CC_Initialize_NET(), "初始化 SDK"); initialized = true; }
        var list = new MyCamera.MV_CC_DEVICE_INFO_LIST();
        Check(MyCamera.MV_CC_EnumDevices_NET(MyCamera.MV_GIGE_DEVICE | MyCamera.MV_USB_DEVICE, ref list), "枚举相机");
        devices.Clear();
        var output = new List<CameraDevice>();
        for (int i = 0; i < list.nDeviceNum; i++)
        {
            var info = Marshal.PtrToStructure<MyCamera.MV_CC_DEVICE_INFO>(list.pDeviceInfo[i]);
            string serial, model, transport;
            if (info.nTLayerType == MyCamera.MV_GIGE_DEVICE)
            {
                var gige = (MyCamera.MV_GIGE_DEVICE_INFO_EX)MyCamera.ByteToStruct(info.SpecialInfo.stGigEInfo, typeof(MyCamera.MV_GIGE_DEVICE_INFO_EX));
                serial = gige.chSerialNumber.TrimEnd('\0'); model = gige.chModelName.TrimEnd('\0'); transport = "GigE";
            }
            else
            {
                var usb = (MyCamera.MV_USB3_DEVICE_INFO_EX)MyCamera.ByteToStruct(info.SpecialInfo.stUsb3VInfo, typeof(MyCamera.MV_USB3_DEVICE_INFO_EX));
                serial = usb.chSerialNumber.TrimEnd('\0'); model = usb.chModelName.TrimEnd('\0'); transport = "USB3";
            }
            string id = transport + ":" + serial;
            devices[id] = info;
            output.Add(new(Id, id, "海康 " + model + " · " + serial, transport));
        }
        return output;
    }
    public IIndustrialCamera Create(CameraDevice device) => devices.TryGetValue(device.Id, out var info)
        ? new HikvisionCamera(device, info) : throw new InvalidOperationException("相机列表已变化，请重新扫描。");
    internal static void Check(int code, string action) { if (code != MyCamera.MV_OK) throw new InvalidOperationException($"海康 {action} 失败：0x{code:X8}"); }
    private static void EnsureRuntime()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86), "MVS", "Runtime", "Win64_x64");
        if (Directory.Exists(path))
        {
            string current = Environment.GetEnvironmentVariable("PATH") ?? "";
            if (!current.Split(';').Contains(path, StringComparer.OrdinalIgnoreCase)) Environment.SetEnvironmentVariable("PATH", path + ";" + current);
        }
    }
#else
    public IReadOnlyList<CameraDevice> Enumerate() => throw new InvalidOperationException("未找到海康 SDK。安装 MVS 后重新构建，或通过 HikvisionSdkPath 指定托管 DLL。");
    public IIndustrialCamera Create(CameraDevice device) => throw new NotSupportedException("海康 SDK 未安装。");
#endif
}

#if HIKVISION_SDK
internal sealed class HikvisionCamera(CameraDevice device, MyCamera.MV_CC_DEVICE_INFO info) : IIndustrialCamera
{
    private readonly MyCamera camera = new();
    private bool created, started;
    public CameraDevice Device => device;
    public bool IsConnected { get; private set; }
    public void Connect()
    {
        try
        {
            HikvisionProvider.Check(camera.MV_CC_CreateDevice_NET(ref info), "创建设备"); created = true;
            HikvisionProvider.Check(camera.MV_CC_OpenDevice_NET(), "打开设备"); IsConnected = true;
            if (info.nTLayerType == MyCamera.MV_GIGE_DEVICE)
            {
                int size = camera.MV_CC_GetOptimalPacketSize_NET();
                if (size > 0) camera.MV_CC_SetIntValueEx_NET("GevSCPSPacketSize", size);
            }
        }
        catch { Dispose(); throw; }
    }
    public IReadOnlyList<CameraParameter> ReadParameters()
    {
        var output = new List<CameraParameter>();
        AddFloat(output, "ExposureTime", "曝光时间", "μs"); AddFloat(output, "Gain", "增益", "dB");
        AddFloat(output, "AcquisitionFrameRate", "采集帧率", "fps");
        AddFloat(output, "ResultingFrameRate", "实际帧率", "fps", true);
        foreach (var (node, label) in new[] { ("Width", "图像宽度"), ("Height", "图像高度"), ("OffsetX", "水平偏移"), ("OffsetY", "垂直偏移") })
        {
            var value = new MyCamera.MVCC_INTVALUE_EX();
            if (camera.MV_CC_GetIntValueEx_NET(node, ref value) == MyCamera.MV_OK)
                output.Add(new() { Node = node, Label = label, Unit = "px", Value = value.nCurValue, Min = value.nMin, Max = value.nMax, Increment = value.nInc, IsInteger = true, IsReadOnly = !Writable(node) });
        }
        AddEnum(output, "ExposureAuto", "自动曝光");
        AddEnum(output, "GainAuto", "自动增益");
        AddEnum(output, "PixelFormat", "像素格式");
        return output;
    }
    private void AddEnum(List<CameraParameter> output, string node, string label)
    {
        var value = new MyCamera.MVCC_ENUMVALUE();
        if (camera.MV_CC_GetEnumValue_NET(node, ref value) != MyCamera.MV_OK) return;
        var choices = new List<CameraChoice>();
        foreach (uint number in value.nSupportValue.Take((int)value.nSupportedNum))
        {
            var entry = new MyCamera.MVCC_ENUMENTRY { nValue = number };
            string text = camera.MV_CC_GetEnumEntrySymbolic_NET(node, ref entry) == MyCamera.MV_OK ? System.Text.Encoding.ASCII.GetString(entry.chSymbolic).TrimEnd('\0') : number.ToString();
            text = text switch { "Off" => "关闭", "Once" => "单次自动", "Continuous" => "连续自动", _ => text };
            choices.Add(new(number, text));
        }
        if (choices.Count > 0) output.Add(new() { Node = node, Label = label, Value = value.nCurValue, Min = choices.Min(c => c.Value), Max = choices.Max(c => c.Value), Choices = choices, IsReadOnly = !Writable(node) });
    }
    private void AddFloat(List<CameraParameter> output, string node, string label, string unit, bool readOnly = false)
    {
        var value = new MyCamera.MVCC_FLOATVALUE();
        if (camera.MV_CC_GetFloatValue_NET(node, ref value) == MyCamera.MV_OK)
            output.Add(new() { Node = node, Label = label, Unit = unit, Value = value.fCurValue, Min = value.fMin, Max = value.fMax, IsReadOnly = readOnly || !Writable(node) });
    }
    private bool Writable(string node)
    {
        var mode = MyCamera.MV_XML_AccessMode.AM_Undefined;
        return camera.MV_XML_GetNodeAccessMode_NET(node, ref mode) == MyCamera.MV_OK && mode == MyCamera.MV_XML_AccessMode.AM_RW;
    }
    private void DisableAutoIfSupported(string node)
    {
        var value = new MyCamera.MVCC_ENUMVALUE();
        if (camera.MV_CC_GetEnumValue_NET(node, ref value) == MyCamera.MV_OK && value.nCurValue != 0)
            HikvisionProvider.Check(camera.MV_CC_SetEnumValue_NET(node, 0), "关闭 " + node);
    }
    public void WriteParameter(CameraParameter parameter)
    {
        parameter.Validate(); if (parameter.IsReadOnly) return;
        if (parameter.HasChoices) { HikvisionProvider.Check(camera.MV_CC_SetEnumValue_NET(parameter.Node, (uint)parameter.Value), "设置 " + parameter.Label); return; }
        if (parameter.Node == "ExposureTime") DisableAutoIfSupported("ExposureAuto");
        if (parameter.Node == "Gain") DisableAutoIfSupported("GainAuto");
        if (parameter.Node == "AcquisitionFrameRate" && Writable("AcquisitionFrameRateEnable"))
            HikvisionProvider.Check(camera.MV_CC_SetBoolValue_NET("AcquisitionFrameRateEnable", true), "启用帧率设置");
        int code = parameter.IsInteger ? camera.MV_CC_SetIntValueEx_NET(parameter.Node, (long)parameter.Value)
            : camera.MV_CC_SetFloatValue_NET(parameter.Node, (float)parameter.Value);
        HikvisionProvider.Check(code, "设置 " + parameter.Label);
    }
    public void SetMode(AcquisitionMode mode)
    {
        HikvisionProvider.Check(camera.MV_CC_SetEnumValue_NET("AcquisitionMode", 2), "设置连续采集模式");
        HikvisionProvider.Check(camera.MV_CC_SetEnumValue_NET("TriggerMode", mode == AcquisitionMode.Continuous ? 0u : 1u), "设置触发模式");
        if (mode != AcquisitionMode.Continuous)
            HikvisionProvider.Check(camera.MV_CC_SetEnumValue_NET("TriggerSource", mode == AcquisitionMode.SoftwareTrigger ? 7u : 0u), "设置触发源");
    }
    public void Start() { HikvisionProvider.Check(camera.MV_CC_StartGrabbing_NET(), "开始采集"); started = true; }
    public void Stop() { if (started) { HikvisionProvider.Check(camera.MV_CC_StopGrabbing_NET(), "停止采集"); started = false; } }
    public void SoftwareTrigger() => HikvisionProvider.Check(camera.MV_CC_SetCommandValue_NET("TriggerSoftware"), "软件触发");
    public Mat? Capture(int timeoutMilliseconds)
    {
        var frame = new MyCamera.MV_FRAME_OUT();
        int code = camera.MV_CC_GetImageBuffer_NET(ref frame, timeoutMilliseconds);
        if (code == MyCamera.MV_E_NODATA) return null;
        HikvisionProvider.Check(code, "取图");
        try
        {
            int w = frame.stFrameInfo.nWidth, h = frame.stFrameInfo.nHeight;
            if (frame.stFrameInfo.enPixelType == MyCamera.MvGvspPixelType.PixelType_Gvsp_Mono8)
            {
                using var view = Mat.FromPixelData(h, w, MatType.CV_8UC1, frame.pBufAddr);
                return view.Clone();
            }
            // 使用 SDK 转换 Bayer/高位深等格式，避免错误解释相机缓冲区。
            var bgr = new Mat(h, w, MatType.CV_8UC3);
            try
            {
                var convert = new MyCamera.MV_PIXEL_CONVERT_PARAM {
                    nWidth = frame.stFrameInfo.nWidth, nHeight = frame.stFrameInfo.nHeight,
                    enSrcPixelType = frame.stFrameInfo.enPixelType, pSrcData = frame.pBufAddr, nSrcDataLen = frame.stFrameInfo.nFrameLen,
                    enDstPixelType = MyCamera.MvGvspPixelType.PixelType_Gvsp_BGR8_Packed,
                    pDstBuffer = bgr.Data, nDstBufferSize = (uint)(w * h * 3) };
                HikvisionProvider.Check(camera.MV_CC_ConvertPixelType_NET(ref convert), "转换像素格式");
                return bgr;
            }
            catch { bgr.Dispose(); throw; }
        }
        finally { camera.MV_CC_FreeImageBuffer_NET(ref frame); }
    }
    public void Dispose()
    {
        try { Stop(); } finally {
            if (IsConnected) { camera.MV_CC_CloseDevice_NET(); IsConnected = false; }
            if (created) { camera.MV_CC_DestroyDevice_NET(); created = false; }
        }
    }
}
#endif
