# Starts 190x4 Arsenal, captures its window once the catalog is loaded and, optionally,
# a few seconds after pressing Install. Used by .github/workflows/screenshot.yml on a clean runner.
param([string]$Exe, [string]$Out, [int]$Wait = 15, [switch]$Run)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $Out | Out-Null
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Win {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, UIntPtr e);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
}
"@
[Win]::SetProcessDPIAware() | Out-Null

function Shot([IntPtr]$h, [string]$name) {
  $r = New-Object Win+RECT
  [Win]::GetWindowRect($h, [ref]$r) | Out-Null
  $bmp = New-Object System.Drawing.Bitmap ($r.Right - $r.Left), ($r.Bottom - $r.Top)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $hdc = $g.GetHdc()
  [Win]::PrintWindow($h, $hdc, 2) | Out-Null
  $g.ReleaseHdc($hdc)
  $g.Dispose()
  $bmp.Save((Join-Path $Out $name), [System.Drawing.Imaging.ImageFormat]::Png)
  $bmp.Dispose()
  return $r
}

$p = Start-Process -FilePath (Resolve-Path $Exe).Path -PassThru
$deadline = (Get-Date).AddSeconds(30)
while ($p.MainWindowHandle -eq 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300; $p.Refresh() }
if ($p.MainWindowHandle -eq 0) { throw 'Arsenal window did not appear' }
$h = $p.MainWindowHandle
Start-Sleep -Seconds $Wait
[Win]::SetForegroundWindow($h) | Out-Null
$r = Shot $h 'window.png'
"window {0}x{1}" -f ($r.Right - $r.Left), ($r.Bottom - $r.Top)

if ($Run) {
  # Center of the Install button in 96-dpi units: x = 718, 42 above the bottom edge (MainForm.ButtonRect).
  $k = ($r.Right - $r.Left) / 860.0
  $x = [int]($r.Left + 718 * $k)
  $y = [int]($r.Bottom - 42 * $k)
  [Win]::SetCursorPos($x, $y) | Out-Null
  Start-Sleep -Milliseconds 300
  [Win]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
  [Win]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
  Start-Sleep -Seconds 12
  Shot $h 'running.png' | Out-Null
}

$screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$full = New-Object System.Drawing.Bitmap $screen.Width, $screen.Height
$g = [System.Drawing.Graphics]::FromImage($full)
$g.CopyFromScreen($screen.Location, [System.Drawing.Point]::Empty, $screen.Size)
$g.Dispose()
$full.Save((Join-Path $Out 'screen.png'), [System.Drawing.Imaging.ImageFormat]::Png)

$log = Join-Path $env:TEMP '190x4-Arsenal\arsenal.log'
if (Test-Path $log) { Copy-Item $log (Join-Path $Out 'arsenal.log') }
Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
