$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $Root

$CscPath = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$WpfDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"

if (-not (Test-Path $CscPath)) {
    throw "csc.exe not found at $CscPath"
}

# 1. Generate high-res multi-size app.ico for taskbar pinning
$AssetsDir = Join-Path $Root "assets"
if (-not (Test-Path $AssetsDir)) { New-Item -ItemType Directory -Path $AssetsDir | Out-Null }
$IcoPath = Join-Path $AssetsDir "app.ico"

Add-Type -AssemblyName System.Drawing

function New-RoundedRectPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $d = $r * 2
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-FanPngBytes([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [float]$size
    $cards = @(
        @{ Angle = -16.0; Top = [System.Drawing.Color]::FromArgb(230, 99, 102, 241); Bot = [System.Drawing.Color]::FromArgb(230, 79, 70, 229); Dx = -0.06; Dy = -0.04 },
        @{ Angle = -4.0;  Top = [System.Drawing.Color]::FromArgb(245, 59, 130, 246); Bot = [System.Drawing.Color]::FromArgb(245, 37, 99, 235); Dx =  0.00; Dy = -0.01 },
        @{ Angle = 9.0;   Top = [System.Drawing.Color]::FromArgb(255, 56, 189, 248); Bot = [System.Drawing.Color]::FromArgb(255, 14, 165, 233); Dx =  0.06; Dy =  0.03 }
    )

    foreach ($c in $cards) {
        $state = $g.Save()
        $g.TranslateTransform($s * 0.5 + $s * $c.Dx, $s * 0.62 + $s * $c.Dy)
        $g.RotateTransform([float]$c.Angle)

        $w = $s * 0.50
        $h = $s * 0.56
        $r = $s * 0.13
        $rect = New-Object System.Drawing.RectangleF((-$w * 0.5), (-$h * 0.72), $w, $h)
        $path = New-RoundedRectPath $rect.X $rect.Y $rect.Width $rect.Height $r
        $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, $c.Top, $c.Bot, 90.0)
        $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(145, 255, 255, 255), [Math]::Max(1.0, $s * 0.028))

        $g.FillPath($brush, $path)
        $g.DrawPath($pen, $path)

        $pen.Dispose(); $brush.Dispose(); $path.Dispose()
        $g.Restore($state)
    }

    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    $bytes = $ms.ToArray()
    $ms.Dispose()
    return ,$bytes
}

# Write multi-resolution PNG-in-ICO file (16, 32, 48, 256)
$sizes = @(16, 32, 48, 256)
$images = @()
foreach ($sz in $sizes) {
    $images += ,@{ Size = $sz; Data = (New-FanPngBytes $sz) }
}

$fs = [System.IO.File]::Create($IcoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
# ICONDIR header
$bw.Write([uint16]0)
$bw.Write([uint16]1)
$bw.Write([uint16]$images.Count)

$offset = 6 + (16 * $images.Count)
foreach ($img in $images) {
    $dim = if ($img.Size -ge 256) { [byte]0 } else { [byte]$img.Size }
    $bw.Write($dim)
    $bw.Write($dim)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$img.Data.Length)
    $bw.Write([uint32]$offset)
    $offset += $img.Data.Length
}
foreach ($img in $images) {
    $bw.Write($img.Data)
}
$bw.Dispose()
$fs.Dispose()
Write-Host "Generated icon: $IcoPath" -ForegroundColor Cyan

# 2. Stop running FanTaskbar.exe if locked (or move aside so build succeeds even while running)
$OutExe = Join-Path $Root "FanTaskbar.exe"
$OldExe = Join-Path $Root "FanTaskbar.old.exe"
Remove-Item $OldExe -Force -ErrorAction SilentlyContinue
$running = Get-Process -Name "FanTaskbar" -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "Stopping existing FanTaskbar instance..." -ForegroundColor Yellow
    $running | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 300
}
if (Test-Path $OutExe) {
    try {
        $fsTest = [System.IO.File]::Open($OutExe, 'Open', 'Write', 'None')
        $fsTest.Dispose()
    } catch {
        Write-Host "FanTaskbar.exe is currently running; moving old binary aside..." -ForegroundColor Yellow
        Move-Item -Path $OutExe -Destination $OldExe -Force
    }
}

# 3. Compile FanTaskbar.exe
$Sources = @(
    (Join-Path $Root "src\Config.cs"),
    (Join-Path $Root "src\IconExtractor.cs"),
    (Join-Path $Root "src\WindowTracker.cs"),
    (Join-Path $Root "src\ShortcutLoader.cs"),
    (Join-Path $Root "src\FanWindow.cs"),
    (Join-Path $Root "src\GroupManagerWindow.cs"),
    (Join-Path $Root "src\TrayController.cs"),
    (Join-Path $Root "src\Program.cs")
)

$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/optimize+",
    "/out:$OutExe",
    "/win32icon:$IcoPath",
    "/r:$WpfDir\PresentationFramework.dll",
    "/r:$WpfDir\PresentationCore.dll",
    "/r:$WpfDir\WindowsBase.dll",
    "/r:System.Xaml.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Runtime.Serialization.dll"
) + $Sources

& $CscPath @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}
Write-Host "Built successfully: $OutExe" -ForegroundColor Green
