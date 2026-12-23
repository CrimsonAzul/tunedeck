# Real program, simulated laptop: turn a profile on, close it cleanly, and see whether it comes back at the next start.
param([string]$Exe)
$dir = Join-Path ([IO.Path]::GetTempPath()) ("tunedeck-last-" + (Get-Date -Format HHmmss)); New-Item -ItemType Directory $dir | Out-Null
function Show-State($w) { "$w -> $((Get-Content "$dir\sim.ini" -ErrorAction SilentlyContinue) -join ' ')   marks: $((Get-ChildItem $dir -Filter *.flag).Name -join ', ')" }
$a = "--demo --tray --folder `"$dir`""
$p = Start-Process $exe -ArgumentList "$a --use Quiet" -PassThru; Start-Sleep 4; Show-State 'turned on'
Start-Process $exe -ArgumentList '--demo --quit'; $ok = $p.WaitForExit(8000); Show-State "closed cleanly ($ok)"
$p = Start-Process $exe -ArgumentList $a -PassThru; Start-Sleep 4; Show-State 'started again'
Start-Process $exe -ArgumentList '--demo --quit'; $ok = $p.WaitForExit(8000); Show-State "closed ($ok)"
