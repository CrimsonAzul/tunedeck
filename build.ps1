# Builds TuneDeck.exe with the C# compiler that ships with Windows.
#   -Out  : where to put the program (default: next to this script)
#   -Extra: extra source file, used for the self-test build
param([string]$Out = (Join-Path $PSScriptRoot 'TuneDeck.exe'), [string]$Extra = '', [string]$Define = '')

$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'

# program icon: a rising fan curve, stored as a PNG inside an .ico
Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap 256, 256
$g = [System.Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'
$g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(25, 25, 25))), 2, 2, 252, 252)
$pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(57, 135, 229)), 22; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
$pts = [System.Drawing.Point[]]@((New-Object System.Drawing.Point 54, 180), (New-Object System.Drawing.Point 110, 158), (New-Object System.Drawing.Point 156, 96), (New-Object System.Drawing.Point 204, 74))
$g.DrawLines($pen, $pts)
foreach ($p in $pts[1], $pts[2]) { $g.FillEllipse([System.Drawing.Brushes]::White, $p.X - 21, $p.Y - 21, 42, 42) }
$g.Dispose()
$ms = New-Object System.IO.MemoryStream; $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose(); $png = $ms.ToArray()
$ico = Join-Path ([System.IO.Path]::GetTempPath()) "tunedeck-$PID.ico"
$bw = New-Object System.IO.BinaryWriter ([System.IO.File]::Create($ico))
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]1)
$bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$png.Length); $bw.Write([uint32]22)
$bw.Write($png); $bw.Close()

$refs = 'PresentationFramework', 'PresentationCore', 'WindowsBase' | ForEach-Object { "/r:$fw\WPF\$_.dll" }
$refs += 'System', 'System.Core', 'System.Xaml', 'System.Drawing', 'System.Windows.Forms', 'System.ServiceProcess', 'System.Web.Extensions', 'System.Management' | ForEach-Object { "/r:$fw\$_.dll" }
$opts = @('/nologo', '/target:winexe', '/optimize+', '/platform:x64', "/win32icon:$ico", "/resource:$PSScriptRoot\Window.xaml,Window.xaml", "/out:$Out")
if ($Extra) { $opts += '/define:SELFTEST' }; if ($Define) { $opts += "/define:$Define" }
$src = @('Hardware.cs', 'Lights.cs', 'Engine.cs', 'Keys.cs', 'Rivals.cs', 'Sim.cs', 'Window.cs', 'Program.cs', 'Updater.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }); if ($Extra) { $src += $Extra }
& "$fw\csc.exe" $opts $refs $src
$code = $LASTEXITCODE
Remove-Item $ico
if ($code -eq 0) { "Built $Out" } else { "Build failed ($code)" }
exit $code
