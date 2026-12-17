$ErrorActionPreference = 'Stop'
$visionAppRoot = $PSScriptRoot
$visionAppOutput = Join-Path $visionAppRoot 'dist/VisionDebug'
if (-not (Test-Path -LiteralPath (Join-Path $visionAppOutput 'VisionDebug.exe'))) { throw '先按使用说明执行 dotnet publish。' }
Copy-Item -LiteralPath (Join-Path $visionAppRoot 'docs/VisionDebug-使用与开发说明.md') -Destination (Join-Path $visionAppOutput 'README.md')
Copy-Item -LiteralPath (Join-Path $visionAppRoot 'docs/功能路线图.md') -Destination $visionAppOutput
Copy-Item -LiteralPath (Join-Path $visionAppRoot 'THIRD-PARTY-NOTICES.md') -Destination $visionAppOutput
[IO.File]::AppendAllText((Join-Path $visionAppOutput 'THIRD-PARTY-NOTICES.md'), "`r`n- Hikrobot MVS managed SDK: MvCameraControl.Net.dll is from the locally installed official MVS SDK. Vendor SDK licensing applies; install the official MVS drivers/runtime on target machines. SDK source and distribution: https://www.hikrobotics.com/ .`r`n")
Copy-Item -LiteralPath (Join-Path $visionAppRoot 'artifacts/wpf-smoke/report.json') -Destination (Join-Path $visionAppOutput 'verification.json')
$visionSampleDirectory = Join-Path $visionAppOutput 'samples'
New-Item -ItemType Directory -Force -Path $visionSampleDirectory | Out-Null
Copy-Item -LiteralPath (Join-Path $visionAppRoot 'artifacts/wpf-smoke/demo.vision.json') -Destination $visionSampleDirectory
$visionImageSamples = Join-Path $visionSampleDirectory 'images'
$visionValidationSamples = Join-Path $visionSampleDirectory 'validation'
New-Item -ItemType Directory -Force -Path $visionImageSamples,(Join-Path $visionValidationSamples 'OK'),(Join-Path $visionValidationSamples 'NG') | Out-Null
Get-ChildItem -LiteralPath (Join-Path $visionAppRoot 'artifacts/wpf-smoke/sample-images') -File -Filter '*.png' | Copy-Item -Destination $visionImageSamples
foreach ($visionSampleLabel in @('OK','NG')) {
    Get-ChildItem -LiteralPath (Join-Path $visionAppRoot "artifacts/wpf-smoke/validation-samples/$visionSampleLabel") -File -Filter '*.png' |
        Copy-Item -Destination (Join-Path $visionValidationSamples $visionSampleLabel)
}
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$visionAppZip = Join-Path $visionAppRoot 'dist/VisionDebug-Windows-x64.zip'
$visionAppTemporaryZip = "$visionAppZip.$([Guid]::NewGuid().ToString('N')).tmp"
try {
    $visionAppArchive = [IO.Compression.ZipFile]::Open($visionAppTemporaryZip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($visionAppFile in Get-ChildItem -LiteralPath $visionAppOutput -File -Recurse) {
            $visionAppRelative = $visionAppFile.FullName.Substring($visionAppOutput.Length + 1).Replace('\','/')
            if ($visionAppRelative.Contains('win-x86') -or $visionAppFile.Name.StartsWith('opencv_videoio_ffmpeg')) { continue }
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($visionAppArchive, $visionAppFile.FullName, $visionAppRelative, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally { $visionAppArchive.Dispose() }
    if ([IO.File]::Exists($visionAppZip)) { [IO.File]::Replace($visionAppTemporaryZip, $visionAppZip, [NullString]::Value) }
    else { [IO.File]::Move($visionAppTemporaryZip, $visionAppZip) }
} finally { [IO.File]::Delete($visionAppTemporaryZip) }
Get-Item -LiteralPath $visionAppZip | Select-Object FullName,Length
