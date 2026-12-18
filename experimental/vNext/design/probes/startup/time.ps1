# Times N process starts of a command; prints median, p90, min and max in milliseconds.
param([int]$N = 30, [string]$Exe, [string[]]$Rest = @())
$t = @()
for ($i = 0; $i -lt $N + 3; $i++) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    & $Exe @Rest | Out-Null
    $sw.Stop()
    if ($i -ge 3) { $t += $sw.Elapsed.TotalMilliseconds }
}
$s = $t | Sort-Object
"{0}: median {1:F1} ms, p90 {2:F1}, min {3:F1}, max {4:F1} ({5} runs after 3 warm-ups)" -f $Exe, $s[[int]($N/2)], $s[[int]($N*0.9)], $s[0], $s[-1], $N
