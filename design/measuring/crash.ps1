# crash.ps1 <puckc.exe> [-After 3000] [-Kill 1] [-Cores 4]: ends workers of its own run of `check --each cases` from
# outside after so many milliseconds, and shows what the run says. It has to exit with 1 and name one file for each.
param([Parameter(Mandatory)][string]$Puckc, [int]$After = 3000, [int]$Kill = 1, [int]$Cores = 4)
$start = [Diagnostics.ProcessStartInfo]::new((Resolve-Path $Puckc).Path, "check --each cases --cache-at out/measuring/crash --cores $Cores")
$start.WorkingDirectory = git rev-parse --show-toplevel; $start.UseShellExecute = $false
$start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
$clock = [Diagnostics.Stopwatch]::StartNew(); $run = [Diagnostics.Process]::Start($start)
$said = $run.StandardOutput.ReadToEndAsync(); $told = $run.StandardError.ReadToEndAsync(); Start-Sleep -Milliseconds $After
# Only children of this run, never another puckc of the machine.
$workers = @(Get-CimInstance Win32_Process -Filter "ParentProcessId = $($run.Id)" | Where-Object ExecutablePath -eq $start.FileName)
"$($workers.Count) workers of the run $($run.Id)"
foreach ($one in $workers | Select-Object -First $Kill) { taskkill /F /PID $one.ProcessId }
$run.WaitForExit(); "exit $($run.ExitCode) after $([math]::Round($clock.Elapsed.TotalSeconds, 1)) s"
($said.Result + $told.Result).Split("`n") | Where-Object { $_ -notmatch 'CPU coverage' } | Select-Object -Last 14
