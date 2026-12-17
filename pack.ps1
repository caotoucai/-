$ErrorActionPreference = 'Stop'
$visionRoot = $PSScriptRoot
$visionPackage = Join-Path $visionRoot 'dist/package'
$visionNuget = Join-Path $env:USERPROFILE '.nuget/packages'
$visionLib = Join-Path $visionPackage 'lib'
$visionLicense = Join-Path $visionPackage 'licenses'
$visionFramework = Join-Path $visionLib 'framework-dependencies'
New-Item -ItemType Directory -Force -Path $visionLib,$visionLicense,$visionFramework | Out-Null
Copy-Item -LiteralPath (Join-Path $visionRoot 'src/IndustrialVision/bin/Release/netstandard2.0/IndustrialVision.dll') -Destination $visionLib
Copy-Item -LiteralPath (Join-Path $visionRoot 'src/IndustrialVision/bin/Release/netstandard2.0/IndustrialVision.xml') -Destination $visionLib
Copy-Item -LiteralPath (Join-Path $visionNuget 'opencvsharp4/4.10.0.20240616/lib/netstandard2.0/OpenCvSharp.dll') -Destination $visionLib
Copy-Item -LiteralPath (Join-Path $visionNuget 'opencvsharp4.runtime.win/4.10.0.20240616/runtimes/win-x64/native/OpenCvSharpExtern.dll') -Destination $visionLib
$visionDependencies = @(
    @('system.memory','4.5.5','System.Memory.dll'),
    @('system.buffers','4.5.1','System.Buffers.dll'),
    @('system.runtime.compilerservices.unsafe','6.0.0','System.Runtime.CompilerServices.Unsafe.dll'),
    @('system.numerics.vectors','4.4.0','System.Numerics.Vectors.dll')
)
foreach ($visionDep in $visionDependencies) {
    Copy-Item -LiteralPath (Join-Path $visionNuget "$($visionDep[0])/$($visionDep[1])/lib/netstandard2.0/$($visionDep[2])") -Destination $visionFramework
    Copy-Item -LiteralPath (Join-Path $visionNuget "$($visionDep[0])/$($visionDep[1])/$($visionDep[0]).nuspec") -Destination $visionLicense
}
Copy-Item -LiteralPath (Join-Path $visionNuget 'opencvsharp4/4.10.0.20240616/opencvsharp4.nuspec') -Destination $visionLicense
Copy-Item -LiteralPath (Join-Path $visionNuget 'opencvsharp4.runtime.win/4.10.0.20240616/opencvsharp4.runtime.win.nuspec') -Destination $visionLicense
Copy-Item -LiteralPath (Join-Path $visionRoot 'README.md'),(Join-Path $visionRoot 'THIRD-PARTY-NOTICES.md') -Destination $visionPackage
Copy-Item -LiteralPath (Join-Path $visionRoot 'artifacts/smoke/benchmark.json') -Destination $visionPackage
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$visionArchivePath = Join-Path $visionRoot 'dist/IndustrialVision-x64.zip'
$visionArchiveStream = [IO.File]::Open($visionArchivePath, [IO.FileMode]::Create)
$visionArchive = New-Object IO.Compression.ZipArchive($visionArchiveStream, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($visionFile in Get-ChildItem -LiteralPath $visionPackage -File -Recurse) {
        $visionRelative = $visionFile.FullName.Substring($visionPackage.Length + 1).Replace('\','/')
        if ($visionRelative.Contains('win-x86') -or $visionFile.Name.StartsWith('opencv_videoio_ffmpeg')) { continue }
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($visionArchive, $visionFile.FullName, $visionRelative, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
} finally { $visionArchive.Dispose(); $visionArchiveStream.Dispose() }
Get-Item -LiteralPath $visionArchivePath | Select-Object FullName,Length
