param(
    [string]$InputImage = "C:\Users\kBen\.gemini\antigravity\brain\644c6f53-e6ef-417f-b416-9d5df18944b3\voxpilot_app_icon_1796461801652.jpg",
    [string]$OutDir = "C:\Users\kBen\.gemini\antigravity\scratch\voxpilot\desktop\Assets"
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

if (-not (Test-Path $OutDir)) {
    New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
}

$src = [System.Drawing.Bitmap]::FromFile($InputImage)
$w = $src.Width
$h = $src.Height

# The squircle occupies the central ~60% of the 1024x1024 canvas (approx 205..819)
$margin = [int]([Math]::Round($w * 0.195))
$cropSize = $w - ($margin * 2)
$cropRect = New-Object System.Drawing.Rectangle($margin, $margin, $cropSize, $cropSize)

function New-RoundedIconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $radius = [single]($size * 0.225)
    $diam = $radius * 2.0
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc(0, 0, $diam, $diam, 180, 90)
    $path.AddArc($size - $diam, 0, $diam, $diam, 270, 90)
    $path.AddArc($size - $diam, $size - $diam, $diam, $diam, 0, 90)
    $path.AddArc(0, $size - $diam, $diam, $diam, 90, 90)
    $path.CloseFigure()

    $g.SetClip($path)
    $destRect = New-Object System.Drawing.Rectangle(0, 0, $size, $size)
    $g.DrawImage($src, $destRect, $cropRect, [System.Drawing.GraphicsUnit]::Pixel)
    $g.ResetClip()

    $path.Dispose()
    $g.Dispose()
    return $bmp
}

# Save 512x512 high-DPI transparent PNG logo
$pngPath = Join-Path $OutDir "voxpilot.png"
$bmp512 = New-RoundedIconBitmap 512
$bmp512.Save($pngPath, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp512.Dispose()

# Build multi-resolution PNG-compressed Windows .ico (16, 32, 48, 64, 128, 256)
$sizes = @(16, 32, 48, 64, 128, 256)
$pngBlobs = New-Object System.Collections.Generic.List[byte[]]

foreach ($sz in $sizes) {
    $b = New-RoundedIconBitmap $sz
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngBlobs.Add($ms.ToArray())
    $ms.Dispose()
    $b.Dispose()
}

$src.Dispose()

$icoPath = Join-Path $OutDir "voxpilot.ico"
$fs = [System.IO.File]::Open($icoPath, [System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter($fs)

# ICONDIR header
$bw.Write([uint16]0)             # Reserved
$bw.Write([uint16]1)             # Type = 1 (Icon)
$bw.Write([uint16]$sizes.Count)  # Image count

$dataOffset = 6 + (16 * $sizes.Count)
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $blob = $pngBlobs[$i]
    $dimByte = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
    $bw.Write($dimByte)                  # Width
    $bw.Write($dimByte)                  # Height
    $bw.Write([byte]0)                   # Color palette
    $bw.Write([byte]0)                   # Reserved
    $bw.Write([uint16]1)                 # Color planes
    $bw.Write([uint16]32)                # Bits per pixel
    $bw.Write([uint32]$blob.Length)      # Image byte size
    $bw.Write([uint32]$dataOffset)       # Offset in file
    $dataOffset += $blob.Length
}

for ($i = 0; $i -lt $sizes.Count; $i++) {
    $bw.Write($pngBlobs[$i])
}

$bw.Flush()
$bw.Dispose()
$fs.Dispose()

Write-Host "Generated $pngPath and $icoPath successfully."
