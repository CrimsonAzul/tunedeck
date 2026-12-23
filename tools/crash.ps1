# Starts TuneDeck in demo mode (simulated laptop), then kills it, freezes it, or ends it together with everything it started,
# and checks that the helper puts the simulated laptop back.     crash.ps1 -Exe <TuneDeck.exe> [-How killed,tree,frozen]
param([string]$Exe, [string[]]$How = @('killed', 'tree', 'frozen'))
Add-Type 'using System; using System.Runtime.InteropServices; public static class Fz { [DllImport("ntdll")] public static extern int NtSuspendProcess(IntPtr h); }'
foreach ($w in ($How -split ',')) {
  $dir = Join-Path ([IO.Path]::GetTempPath()) "tunedeck-crash-$w-$PID"; New-Item -ItemType Directory $dir -Force | Out-Null; $sim = "$dir\sim.ini"
  $p = Start-Process $Exe -ArgumentList "--demo --tray --folder `"$dir`" --use Performance" -PassThru; $null = $p.Handle; Start-Sleep 5
  $guard = Get-CimInstance Win32_Process -Filter "Name='TuneDeck.exe'" | Where-Object { $_.CommandLine -match "--guard $($p.Id) " }
  "$w : on          -> $((Get-Content $sim) -join ' ')   helper: $([bool]$guard)"; $t = Get-Date
  if ($w -eq 'killed') { $p.Kill() } elseif ($w -eq 'tree') { taskkill /PID $p.Id /T /F | Out-Null } else { [void][Fz]::NtSuspendProcess($p.Handle) }
  while (((Get-Content $sim) -notcontains 'fans=laptop') -and ((Get-Date) - $t).TotalSeconds -lt 45) { Start-Sleep -Milliseconds 250 }
  $s = [math]::Round(((Get-Date) - $t).TotalSeconds, 1); $ok = ((Get-Content $sim) -contains 'fans=laptop') -and ((Get-Content $sim) -contains 'mode=0'); Start-Sleep 1
  "$w : $(if ($ok) { 'PUT BACK' } else { 'NOT PUT BACK' }) after $s s -> $((Get-Content $sim) -join ' ')   still running: $(@(Get-Process -Id $p.Id, $guard.ProcessId -ErrorAction SilentlyContinue).Count)"
}
