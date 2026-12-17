# IndustrialVision 基础视觉 DLL

WPF 视觉调试软件支持相机采集、模板定位、直线交点、灰度统计、斑点检测、OK/NG 判定、文件夹批测、样本核验及证据包导出。打开根目录 `VisionDebug.sln` 启动 `VisionDebug.App`，或解压 `dist/VisionDebug-Windows-x64.zip` 运行。[软件使用与开发说明](docs/VisionDebug-使用与开发说明.md) · [后续功能建议](docs/功能路线图.md)。

Windows x64，C#，.NET Standard 2.0；可供 .NET Framework 4.8、.NET 6/8/9 引用。运行验证使用 .NET 8，其他调用框架需在目标环境验证。图像算法采用 OpenCV 4.10 CPU 实现。

## 交付内容与引用

`dist/IndustrialVision-x64.zip` 包含 `lib`（DLL、XML API 文档和原生依赖）、`demo`（.NET 8 命令行示例）及说明。源码位于 `src/IndustrialVision`，基准结果在 `artifacts/smoke/benchmark.json`。

现有项目可直接添加 `IndustrialVision.dll` 和 `OpenCvSharp.dll` 引用，将 `OpenCvSharpExtern.dll` 复制到程序输出目录。.NET Framework 4.8 还应复制 `framework-dependencies` 中的依赖 DLL，并启用自动绑定重定向（`AutoGenerateBindingRedirects=true`）；使用项目引用/NuGet 可自动处理这些依赖。项目平台设为 **x64**，运行机器需安装 Microsoft Visual C++ 2015–2022 x64 运行库。DLL 不是单文件：OpenCV 原生依赖必须一起部署。

源码项目推荐直接添加项目引用，由 NuGet 自动处理依赖：

```xml
<ItemGroup>
  <ProjectReference Include="路径/src/IndustrialVision/IndustrialVision.csproj" />
</ItemGroup>
```

## 建立与复用模板

在清晰的基准图上选择紧贴单个零件的矩形 ROI，避免包含其他零件及大面积无关背景。该模板姿态为 **0°**；模板只需建立一次，可保存、加载并复用。

```csharp
using IndustrialVision;
using OpenCvSharp;

using var reference = Cv2.ImRead("reference.png", ImreadModes.Grayscale);
using var model = VisionTemplate.Create(reference, new Rect(100, 80, 160, 128),
    new TemplateOptions {
        MinAngle = -180, MaxAngle = 180,
        CoarseAngleStep = 5, FineAngleStep = 1, CoarseScale = 0.125
    });
model.Save("part.ivt");
model.WarmUp(); // 放在初始化阶段，消除首张角度缓存开销

using var frame = Cv2.ImRead("incoming.png", ImreadModes.Grayscale);
var result = TemplateMatcher.Detect(frame, model, new MatchOptions {
    MinSimilarity = 0.8, MaxMatches = 20, MaxCandidates = 80,
    // SearchRoi = new Rect(0, 0, 1200, 1000) // 可选；默认整张图
});
Console.WriteLine($"数量={result.Count}，算法耗时={result.ElapsedMilliseconds:F2}ms");
foreach (var item in result.Matches)
    Console.WriteLine($"中心=({item.Center.X:F2},{item.Center.Y:F2})，相似度={item.Similarity:F3}，角度={item.Angle:F1}°");
```

加载：`using var model = VisionTemplate.Load("part.ivt");`。修改搜索角度范围时重新建立模型；模板保存文件包含角度设置。

### 自定义模板输出定位点

建立模板时通过 `TemplateOptions.OutputOffsetX` / `OutputOffsetY` 指定相对模板像素中心 `((宽-1)/2, (高-1)/2)` 的偏移，单位为像素，X 向右、Y 向下。默认均为 0，也可指定模板外的产品定位点。

```csharp
using var model = VisionTemplate.Create(reference, new Rect(100, 80, 160, 128),
    new TemplateOptions { OutputOffsetX = 30, OutputOffsetY = -15 });
var result = TemplateMatcher.Detect(frame, model);
foreach (var match in result.Matches)
    Console.WriteLine($"X={match.X:F2}, Y={match.Y:F2}, ANGLE={match.Angle:F1}");
```

`OutputPoint`（及 `X` / `Y`）为所选点随匹配姿态旋转后的原图坐标；`Center` 保留匹配区域几何中心，`Bounds` 和数量去重仍以几何中心为准。角度 θ 为图上逆时针正方向：输出 X = Center.X + dx·cosθ + dy·sinθ，输出 Y = Center.Y − dx·sinθ + dy·cosθ。输出点会随新版本模板文件保存（格式 2）；本版本仍可加载格式 1 模板，默认中心输出，旧版 DLL 无法加载格式 2。

相机 Gray8 数组直接调用，无需转 Bitmap、保存图片或压缩：

```csharp
var result = TemplateMatcher.Detect(cameraBytes, width, height, stride, model);
```

若相机 SDK 已提供 `Mat`，直接传入 Mat。调用同步完成，期间图像缓冲区必须保持有效且不被相机覆盖。支持 Gray8、BGR24、BGRA32；黑白相机使用 Gray8 最省转换时间。

所有结果坐标均为原图坐标，X 向右，Y 向下。匹配角度正值表示图上逆时针；`Bounds` 使用 OpenCV 自身的角度约定，因此其角度为匹配角度的相反数。相似度是 0～1 的灰度归一化相关系数，不是概率。角度精度由步长决定，默认为 1°；位置为像素级，未实现亚像素匹配。

`Count` 是超过阈值且经中心距离去重后的目标数。`CandidateLimitReached` 或 `MatchLimitReached` 为 true 时数量可能被限制，应增大对应上限。密集零件需要调整 `MinCenterDistance`，默认是模板短边的 40%；过大可能合并相邻目标，过小可能重复计数。

## 找直线与交点

```csharp
var horizontal = LineDetector.FindLine(frame, new Rect(100, 170, 300, 60),
    new LineOptions { ExpectedAngle = 0, AngleTolerance = 15, MinLength = 50 });
if (horizontal != null)
    Console.WriteLine($"起点={horizontal.Start}，终点={horizontal.End}，角度={horizontal.Angle:F2}，拟合误差={horizontal.RmsError:F2}px");

var cross = LineDetector.FindIntersection(frame,
    new Rect(100, 170, 300, 60), new Rect(420, 250, 60, 250),
    new LineOptions { ExpectedAngle = 0 },
    new LineOptions { ExpectedAngle = 90 });
if (cross.Status == IntersectionStatus.Success)
    Console.WriteLine($"交点={cross.Point.Value}");
```

单线先在 ROI 内执行 Canny/Hough，选择满足方向约束的最长线段，再用附近边缘点进行最小二乘拟合。可设置 Canny 阈值、最短长度、断线连接距离和拟合距离。ROI 应尽量只包含所需边缘；粗黑/白线的两侧边缘都可被检测，算法不保证返回线条中心。

找不到直线返回 null。两线交点返回明确状态：Success、FirstLineNotFound、SecondLineNotFound、Parallel。求的是两条直线无限延长后的交点，可能落在 ROI/图像之外；默认夹角小于 2° 视为近似平行，可通过 `minCrossAngle` 调整。直线角度在 0～180°，以图像 X 轴为基准，Y 向下，与模板旋转角度约定不同。

## 速度与适用范围

默认全角度 **−180°～+180°**。算法使用低分辨率粗定位（角度并行）、采样点局部姿态筛选和完整像素掩膜相关评分。模板角度图像会缓存；`WarmUp()` 换取稳定首帧耗时，但模板很大或角度步长很细时会占用更多内存。库不修改应用全局 OpenCV 线程数；示例设为 1，基准设为 4，实际应针对 CPU 调整以避免线程竞争。

500 万像素下的实际结果见随包 `benchmark.json`：2448×2048 Gray8、160×128 模板、3 个目标、全角度、模板预热、25 次运行。耗时不包含拍照、磁盘读图及解码，合成图仅用于算法验证，不能保证所有来料几十毫秒。纹理复杂、目标多、模板小、CPU 较慢等情况可能显著增加耗时。

优先缩小 ROI，按产线实际最大目标数设置 `MaxMatches` 和 `MaxCandidates`。降低 `CoarseThreshold` 可改善召回率但增加精搜索量；增大粗搜索步长可加速，但细长/大模板可能漏检。粗搜索最短边保留至少 16 像素，小模板的缩放比例会自动提高。

当前支持固定尺度、平面旋转和灰度相关匹配；未实现缩放、透视、形变或重遮挡匹配。对称模板可能有多个等价角度。相似度阈值、粗阈值及模板 ROI 需要根据实际良品/不良品图像调试；灰度相似不等于缺陷判定。模板旋转后的矩形包围区域需能完整放入搜索 ROI，贴边或被裁切的目标可能漏检。

相同模板的检测/预热/释放使用锁串行保护；不同模板可并行。避免共享 Mat 的同时写入；`VisionTemplate`、`Mat` 均应 Dispose。输入参数越界、低对比度模板、无效图像会抛出异常。

## 构建与验证

```powershell
dotnet build src/IndustrialVision/IndustrialVision.csproj -c Release
dotnet run --project tests/IndustrialVision.Smoke/IndustrialVision.Smoke.csproj -c Release -- artifacts/smoke
dotnet run --project examples/IndustrialVision.Demo/IndustrialVision.Demo.csproj -c Release -- match artifacts/smoke/incoming-5mp.png artifacts/smoke/part.ivt
```

测试包含多目标数量/角度/位置、±180° 边界、直角旋转、亮度与噪声、保存加载、ROI 坐标、相机缓冲区行步长、空图、单线、斜线、交点、平行线和缺线。后续可在此库加入圆、距离、标定或缺陷检测模块，而无需改变现有接口。

OpenCvSharp/OpenCV 许可信息与来源在随包 `THIRD-PARTY-NOTICES.md`，NuGet 原始许可元数据也随包保存。
