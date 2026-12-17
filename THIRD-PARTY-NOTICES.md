# Third-party components

- OpenCvSharp4 and OpenCvSharp4.runtime.win 4.10.0.20240616: shimat, Apache-2.0. Source: https://github.com/shimat/opencvsharp . License: https://licenses.nuget.org/Apache-2.0 . Original package metadata is included in `licenses`.
- OpenCV 4.10: OpenCV contributors, Apache-2.0. Source and license: https://github.com/opencv/opencv/blob/4.10.0/LICENSE . Native build may contain additional third-party components; upstream build information and notices: https://github.com/opencv/opencv/tree/4.10.0/3rdparty . Retain applicable upstream notices when redistributing.
- Framework dependency assemblies System.Memory 4.5.5, System.Buffers 4.5.1, System.Runtime.CompilerServices.Unsafe 6.0.0, System.Numerics.Vectors 4.4.0: Microsoft/.NET Foundation, MIT. Source: https://github.com/dotnet/runtime . License: https://github.com/dotnet/runtime/blob/main/LICENSE.TXT . Original NuGet metadata is included.

The library only uses still-image processing. Optional OpenCV FFmpeg video plugins are excluded from the delivery archive.
