<#
  Generates the application icons (app.ico / tray.ico) with GDI+ so the repo needs no binary design tooling.
  Logo: indigo→violet rounded square, white magnifier, small "AI" sparkle.
  Usage: powershell -File eng/make-icons.ps1
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root 'src\LocalSearch.App\Assets'
New-Item -ItemType Directory -Force $assets | Out-Null

function New-LogoBitmap([int]$size, [bool]$tray) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = [single]$size

    # Rounded square background with diagonal gradient.
    $pad = if ($tray) { 0.0 } else { $s * 0.04 }
    $w = $s - 2 * $pad
    $r = $w * 0.24
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($pad, $pad, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($pad + $w - 2 * $r, $pad, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($pad + $w - 2 * $r, $pad + $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc($pad, $pad + $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $c1 = [System.Drawing.Color]::FromArgb(255, 79, 107, 255)
    $c2 = [System.Drawing.Color]::FromArgb(255, 139, 92, 246)
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF $s, $s), $c1, $c2
    $g.FillPath($brush, $path)

    # Magnifier ring + handle.
    $white = [System.Drawing.Color]::White
    $stroke = [Math]::Max(1.5, $s * 0.085)
    $pen = New-Object System.Drawing.Pen $white, $stroke
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $cx = $s * 0.43; $cy = $s * 0.47; $rad = $s * 0.20
    $g.DrawEllipse($pen, $cx - $rad, $cy - $rad, 2 * $rad, 2 * $rad)
    $hx1 = $cx + $rad * 0.72; $hy1 = $cy + $rad * 0.72
    $g.DrawLine($pen, $hx1, $hy1, $s * 0.76, $s * 0.80)

    # Four-point sparkle (top-right).
    if ($size -ge 20) {
        $sx = $s * 0.73; $sy = $s * 0.25; $sr = $s * 0.12; $si = $sr * 0.28
        $pts = @(
            (New-Object System.Drawing.PointF $sx, ($sy - $sr)),
            (New-Object System.Drawing.PointF ($sx + $si), ($sy - $si)),
            (New-Object System.Drawing.PointF ($sx + $sr), $sy),
            (New-Object System.Drawing.PointF ($sx + $si), ($sy + $si)),
            (New-Object System.Drawing.PointF $sx, ($sy + $sr)),
            (New-Object System.Drawing.PointF ($sx - $si), ($sy + $si)),
            (New-Object System.Drawing.PointF ($sx - $sr), $sy),
            (New-Object System.Drawing.PointF ($sx - $si), ($sy - $si))
        )
        $spark = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 255, 228, 140))
        $g.FillPolygon($spark, $pts)
    }
    $g.Dispose()
    return $bmp
}

function Write-Ico([string]$file, [int[]]$sizes, [bool]$tray) {
    $images = @()
    foreach ($sz in $sizes) {
        $bmp = New-LogoBitmap $sz $tray
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $images += , @($sz, $ms.ToArray())
        $bmp.Dispose()
    }
    $out = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $out
    $bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$images.Count)
    $offset = 6 + 16 * $images.Count
    foreach ($img in $images) {
        $sz = $img[0]; $data = $img[1]
        $dim = if ($sz -ge 256) { 0 } else { $sz }
        $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([UInt16]1); $bw.Write([UInt16]32)
        $bw.Write([UInt32]$data.Length); $bw.Write([UInt32]$offset)
        $offset += $data.Length
    }
    foreach ($img in $images) { $bw.Write([byte[]]$img[1]) }
    $bw.Flush()
    [System.IO.File]::WriteAllBytes($file, $out.ToArray())
    Write-Host "wrote $file"
}

Write-Ico (Join-Path $assets 'app.ico') @(16, 20, 24, 32, 40, 48, 64, 128, 256) $false
Write-Ico (Join-Path $assets 'tray.ico') @(16, 20, 24, 32, 48) $true

# PNG for the web UI / README.
$png = New-LogoBitmap 256 $false
$webPublic = Join-Path $root 'src\web\public'
New-Item -ItemType Directory -Force $webPublic | Out-Null
$png.Save((Join-Path $webPublic 'logo-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$png.Dispose()
