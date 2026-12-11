<#
.SYNOPSIS
    将一张 JPEG/PNG/BMP 图片转换为多尺寸 ICO 图标文件。

.DESCRIPTION
    仅依赖 .NET Framework 自带的 System.Drawing，无需安装 Pillow / ImageMagick。
    生成规则（兼顾 Windows Shell 与 .NET Framework 4.8 的兼容性）：
      - 16/24/32/48/64 像素：使用 32bpp BMP(DIB) 帧，老版本 GDI+/System.Drawing.Icon 也能识别；
      - 128/256 像素：使用 PNG 压缩帧，避免 ICO 体积过大。
    默认输出到脚本所在目录，文件名与源图相同、扩展名为 .ico。

.PARAMETER SourceImagePath
    源图路径，默认取脚本同目录下的 msif.jpg。

.PARAMETER OutputIconPath
    输出 ICO 路径，默认取脚本同目录下的 msif.ico。

.PARAMETER IconSizes
    需要打包的尺寸集合，默认 16,24,32,48,64,128,256。

.PARAMETER MakeWhiteTransparent
    把接近纯白的像素改写成全透明（适合源图是白底的情况）。

.PARAMETER PngFrameMinSize
    大于等于该尺寸的帧使用 PNG 压缩，默认 128。
    若目标程序对 PNG 帧兼容性存疑，可传 65535 强制全部使用 BMP(DIB) 帧（体积会变大）。

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File .\Convert-JpgToIco.ps1

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File .\Convert-JpgToIco.ps1 -MakeWhiteTransparent
#>
[CmdletBinding()]
param(
    [string]$SourceImagePath = (Join-Path $PSScriptRoot 'msif.jpg'),
    [string]$OutputIconPath = (Join-Path $PSScriptRoot 'msif.ico'),
    [int[]]$IconSizes = @(16, 24, 32, 48, 64, 128, 256),
    [switch]$MakeWhiteTransparent,
    [int]$PngFrameMinSize = 128
)

$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing

function Get-PngFrameBytes {
    param([System.Drawing.Bitmap]$Bitmap)

    $memoryStream = New-Object System.IO.MemoryStream
    try {
        $Bitmap.Save($memoryStream, [System.Drawing.Imaging.ImageFormat]::Png)
        # 前置逗号：保证返回 byte[] 整体而不是被管道展开成 Object[]
        return , $memoryStream.ToArray()
    } finally {
        $memoryStream.Dispose()
    }
}

function Get-DibFrameBytes {
    param([System.Drawing.Bitmap]$Bitmap)

    $width = $Bitmap.Width
    $height = $Bitmap.Height
    $rectangle = New-Object System.Drawing.Rectangle -ArgumentList 0, 0, $width, $height
    $pixelData = $Bitmap.LockBits(
        $rectangle,
        [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
        [System.Drawing.Imaging.PixelFormat]::Format32bppArgb
    )
    try {
        $stride = $pixelData.Stride
        $pixelBuffer = New-Object byte[] ($stride * $height)
        [System.Runtime.InteropServices.Marshal]::Copy($pixelData.Scan0, $pixelBuffer, 0, $pixelBuffer.Length)
    } finally {
        $Bitmap.UnlockBits($pixelData)
    }

    $memoryStream = New-Object System.IO.MemoryStream
    $writer = New-Object System.IO.BinaryWriter($memoryStream)
    try {
        # BITMAPINFOHEADER：高度取 2 倍，表示 XOR 图像 + AND 掩码
        $writer.Write([int]40)
        $writer.Write([int]$width)
        $writer.Write([int]($height * 2))
        $writer.Write([int16]1)
        $writer.Write([int16]32)
        $writer.Write([int]0)
        $writer.Write([int]($width * $height * 4))
        $writer.Write([int]0)
        $writer.Write([int]0)
        $writer.Write([int]0)
        $writer.Write([int]0)

        # XOR 位图：BGRA 顺序、自下而上
        for ($row = $height - 1; $row -ge 0; $row--) {
            $writer.Write($pixelBuffer, $row * $stride, $width * 4)
        }

        # AND 掩码：32 位色图标按惯例全部置 0，透明度交由 alpha 通道决定
        $maskRowBytes = [int]([math]::Ceiling($width / 32.0) * 4)
        $maskBuffer = New-Object byte[] ($maskRowBytes * $height)
        $writer.Write($maskBuffer, 0, $maskBuffer.Length)

        $writer.Flush()
        # 前置逗号：保证返回 byte[] 整体而不是被管道展开成 Object[]
        return , $memoryStream.ToArray()
    } finally {
        $writer.Dispose()
        $memoryStream.Dispose()
    }
}

function New-ScaledBitmap {
    param(
        [System.Drawing.Bitmap]$SourceBitmap,
        [int]$TargetSize
    )

    $scaledBitmap = New-Object System.Drawing.Bitmap -ArgumentList $TargetSize, $TargetSize, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [System.Drawing.Graphics]::FromImage($scaledBitmap)
    try {
        $graphics.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $graphics.Clear([System.Drawing.Color]::Transparent)
        $destinationRectangle = New-Object System.Drawing.Rectangle -ArgumentList 0, 0, $TargetSize, $TargetSize
        $graphics.DrawImage($SourceBitmap, $destinationRectangle)
    } finally {
        $graphics.Dispose()
    }

    return $scaledBitmap
}

function Remove-WhiteBackground {
    param([System.Drawing.Bitmap]$Bitmap)

    $width = $Bitmap.Width
    $height = $Bitmap.Height
    for ($y = 0; $y -lt $height; $y++) {
        for ($x = 0; $x -lt $width; $x++) {
            $pixel = $Bitmap.GetPixel($x, $y)
            if ($pixel.R -ge 245 -and $pixel.G -ge 245 -and $pixel.B -ge 245) {
                $Bitmap.SetPixel($x, $y, [System.Drawing.Color]::Transparent)
            }
        }
    }
}

if (-not (Test-Path -LiteralPath $SourceImagePath)) {
    throw "找不到源图：$SourceImagePath"
}

$SourceImagePath = (Resolve-Path -LiteralPath $SourceImagePath).ProviderPath
$outputDirectory = Split-Path -Parent $OutputIconPath
if (-not [string]::IsNullOrEmpty($outputDirectory) -and -not (Test-Path -LiteralPath $outputDirectory)) {
    New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
}
# 相对路径按脚本所在目录解析，避免受调用方当前目录影响
if (-not [System.IO.Path]::IsPathRooted($OutputIconPath)) {
    $OutputIconPath = Join-Path $PSScriptRoot $OutputIconPath
}
$OutputIconPath = [System.IO.Path]::GetFullPath($OutputIconPath)

$sourceBitmap = New-Object System.Drawing.Bitmap -ArgumentList $SourceImagePath
$frames = New-Object System.Collections.ArrayList
try {
    if ($MakeWhiteTransparent) {
        $sourceSize = [math]::Max($sourceBitmap.Width, $sourceBitmap.Height)
        $workingBitmap = New-ScaledBitmap -SourceBitmap $sourceBitmap -TargetSize $sourceSize
        $sourceBitmap.Dispose()
        $sourceBitmap = $workingBitmap
        Remove-WhiteBackground -Bitmap $sourceBitmap
    }

    foreach ($iconSize in $IconSizes) {
        $scaledBitmap = New-ScaledBitmap -SourceBitmap $sourceBitmap -TargetSize $iconSize
        try {
            if ($iconSize -ge $PngFrameMinSize) {
                [byte[]]$frameBytes = Get-PngFrameBytes -Bitmap $scaledBitmap
                $frameFormat = 'PNG'
            } else {
                [byte[]]$frameBytes = Get-DibFrameBytes -Bitmap $scaledBitmap
                $frameFormat = 'BMP'
            }
            [void]$frames.Add([pscustomobject]@{
                    Size   = $iconSize
                    Format = $frameFormat
                    Bytes  = $frameBytes
                })
            Write-Verbose ("已生成 {0}x{0} 帧（{1}，{2} 字节）" -f $iconSize, $frameFormat, $frameBytes.Length)
        } finally {
            $scaledBitmap.Dispose()
        }
    }
} finally {
    if ($null -ne $sourceBitmap) {
        $sourceBitmap.Dispose()
    }
}

if ($frames.Count -eq 0) {
    throw '没有生成任何图标帧，请检查 -IconSizes 参数。'
}

# ICONDIR(6 字节) + 每帧 ICONDIRENTRY(16 字节) + 各帧图像数据
$frameOffset = 6 + 16 * $frames.Count
$outputStream = New-Object System.IO.MemoryStream
$outputWriter = New-Object System.IO.BinaryWriter($outputStream)
try {
    $outputWriter.Write([int16]0)            # 保留字段，必须为 0
    $outputWriter.Write([int16]1)            # 类型：1 = 图标
    $outputWriter.Write([int16]$frames.Count)

    foreach ($frame in $frames) {
        # 宽高字段为 1 字节，256 用 0 表示
        $dimensionByte = [byte]0
        if ($frame.Size -lt 256) {
            $dimensionByte = [byte]$frame.Size
        }
        $outputWriter.Write($dimensionByte)
        $outputWriter.Write($dimensionByte)
        $outputWriter.Write([byte]0)          # 调色板颜色数，真彩色为 0
        $outputWriter.Write([byte]0)          # 保留字段
        $outputWriter.Write([int16]1)         # 色彩平面数
        $outputWriter.Write([int16]32)        # 位深
        $outputWriter.Write([int]$frame.Bytes.Length)
        $outputWriter.Write([int]$frameOffset)
        $frameOffset += $frame.Bytes.Length
    }

    foreach ($frame in $frames) {
        $outputWriter.Write($frame.Bytes, 0, $frame.Bytes.Length)
    }

    $outputWriter.Flush()
    [System.IO.File]::WriteAllBytes($OutputIconPath, $outputStream.ToArray())
} finally {
    $outputWriter.Dispose()
    $outputStream.Dispose()
}

# 回读校验：按 ICONDIR 解析尺寸列表，确认文件结构正确
$iconBytes = [System.IO.File]::ReadAllBytes($OutputIconPath)
$frameCountInFile = [System.BitConverter]::ToUInt16($iconBytes, 4)
$sizeList = New-Object System.Collections.ArrayList
for ($index = 0; $index -lt $frameCountInFile; $index++) {
    $entryStart = 6 + 16 * $index
    $declaredSize = 256
    if ($iconBytes[$entryStart] -ne 0) {
        $declaredSize = [int]$iconBytes[$entryStart]
    }
    [void]$sizeList.Add($declaredSize)
}

Write-Host ("源图     ：{0}" -f $SourceImagePath)
Write-Host ("输出图标 ：{0}" -f $OutputIconPath)
Write-Host ("包含尺寸 ：{0}" -f ($sizeList -join ', '))
Write-Host ("文件大小 ：{0:N0} 字节" -f $iconBytes.Length)
