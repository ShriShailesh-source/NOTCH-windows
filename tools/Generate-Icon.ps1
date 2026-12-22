param(
    [string]$OutputPath = "src\Island.App\Assets\island.ico"
)

Add-Type -AssemblyName System.Drawing

$dir = Split-Path -Parent $OutputPath
if ($dir -and -not (Test-Path $dir)) {
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
}

# Generate a crisp 256x256 PNG-backed ICO (supported natively by Windows Vista+/WPF/Explorer)
$size = 256
$bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.Clear([System.Drawing.Color]::Transparent)

# Outer dark obsidian rounded squircle
$bgRect = New-Object System.Drawing.RectangleF 12, 12, 232, 232
$bgPath = New-Object System.Drawing.Drawing2D.GraphicsPath
$r = 56
$bgPath.AddArc($bgRect.X, $bgRect.Y, $r, $r, 180, 90)
$bgPath.AddArc($bgRect.Right - $r, $bgRect.Y, $r, $r, 270, 90)
$bgPath.AddArc($bgRect.Right - $r, $bgRect.Bottom - $r, $r, $r, 0, 90)
$bgPath.AddArc($bgRect.X, $bgRect.Bottom - $r, $r, $r, 90, 90)
$bgPath.CloseFigure()

$bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
    (New-Object System.Drawing.PointF 0, 12),
    (New-Object System.Drawing.PointF 0, 244),
    [System.Drawing.Color]::FromArgb(255, 22, 24, 30),
    [System.Drawing.Color]::FromArgb(255, 8, 9, 12))
$g.FillPath($bgBrush, $bgPath)

$rimPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(75, 255, 255, 255)), 3
$g.DrawPath($rimPen, $bgPath)

# Central Dynamic Island capsule
$capPath = New-Object System.Drawing.Drawing2D.GraphicsPath
$cx = 40; $cy = 96; $cw = 176; $ch = 64; $cr = 64
$capPath.AddArc($cx, $cy, $cr, $cr, 180, 90)
$capPath.AddArc($cx + $cw - $cr, $cy, $cr, $cr, 270, 90)
$capPath.AddArc($cx + $cw - $cr, $cy + $ch - $cr, $cr, $cr, 0, 90)
$capPath.AddArc($cx, $cy + $ch - $cr, $cr, $cr, 90, 90)
$capPath.CloseFigure()

$capBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 4, 5, 7))
$g.FillPath($capBrush, $capPath)
$capPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(140, 232, 197, 176)), 3
$g.DrawPath($capPen, $capPath)

# Subtle warm champagne dot + rose pill inside capsule
$dotBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 232, 197, 176))
$g.FillEllipse($dotBrush, 68, 118, 20, 20)

$barBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 242, 184, 198))
$g.FillRectangle($barBrush, 112, 122, 74, 12)

$msPng = New-Object System.IO.MemoryStream
$bmp.Save($msPng, [System.Drawing.Imaging.ImageFormat]::Png)
$pngBytes = $msPng.ToArray()

# Write valid ICO header + PNG directory entry
$fs = [System.IO.File]::Create($OutputPath)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0)             # Reserved
$bw.Write([UInt16]1)             # Type = Icon
$bw.Write([UInt16]1)             # Image count = 1
$bw.Write([Byte]0)               # Width (0 = 256)
$bw.Write([Byte]0)               # Height (0 = 256)
$bw.Write([Byte]0)               # Color count
$bw.Write([Byte]0)               # Reserved
$bw.Write([UInt16]1)             # Planes
$bw.Write([UInt16]32)            # BPP
$bw.Write([UInt32]$pngBytes.Length)
$bw.Write([UInt32]22)            # Offset of image data
$bw.Write($pngBytes)
$bw.Dispose()
$fs.Dispose()

$g.Dispose()
$bmp.Dispose()
$msPng.Dispose()
Write-Output "Generated icon: $OutputPath ($($pngBytes.Length) bytes PNG payload)"
