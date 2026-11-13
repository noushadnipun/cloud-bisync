# Builds E:\CloudBiSync\CloudBiSync.exe with the C# compiler that ships with Windows (.NET Framework 4).
# Run:  powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = 'Stop'
$src  = $PSScriptRoot
$out  = Join-Path (Split-Path $src -Parent) 'CloudBiSync.exe'
$ico  = Join-Path $src 'app.ico'
$csc  = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'

# Simple app icon (blue tile with two-way arrows), generated once.
if (-not (Test-Path $ico)) {
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object System.Drawing.Bitmap 64, 64
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([System.Drawing.Color]::Transparent)
    $brush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 37, 99, 235))
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $r = 14; $path.AddArc(2, 2, $r, $r, 180, 90); $path.AddArc(62 - $r, 2, $r, $r, 270, 90)
    $path.AddArc(62 - $r, 62 - $r, $r, $r, 0, 90); $path.AddArc(2, 62 - $r, $r, $r, 90, 90); $path.CloseFigure()
    $g.FillPath($brush, $path)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), 6
    $pen.EndCap = 'ArrowAnchor'
    $g.DrawLine($pen, 14, 24, 50, 24)
    $g.DrawLine($pen, 50, 42, 14, 42)
    $g.Dispose()
    $icon = [System.Drawing.Icon]::FromHandle($bmp.GetHicon())
    $fs = [System.IO.File]::Create($ico); $icon.Save($fs); $fs.Close()
}

# If the app is open, its exe is locked. Windows still allows renaming a running exe,
# so move it aside; the open window keeps working and the next start uses the new build.
$old = [IO.Path]::ChangeExtension($out, '.old.exe')
if (Test-Path $old) { Remove-Item $old -Force -ErrorAction SilentlyContinue }
if (Test-Path $out) {
    try { [IO.File]::Open($out, 'Open', 'ReadWrite', 'None').Close() }
    catch { Move-Item $out $old -Force; "App is open: old version moved aside. Reopen the app to use the new one." }
}

& $csc /nologo /target:winexe /optimize+ /codepage:65001 "/out:$out" "/win32icon:$ico" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll `
    (Join-Path $src 'CloudBiSync.cs')
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
"Built: $out"
