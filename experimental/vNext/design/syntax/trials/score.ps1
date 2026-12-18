# Score archived trials by results.md's checker rules: one row per run and task, read from attempts.jsonl in file order.
# The log keeps each submission's exact bytes. Archived slice.puck files follow the repository's LF rule.
param([string]$Root = $PSScriptRoot)
$ErrorActionPreference = 'Stop'
foreach ($run in Get-ChildItem -Directory -LiteralPath $Root | Sort-Object Name) {
    $log = Join-Path $run.FullName 'attempts.jsonl'
    if (!(Test-Path -LiteralPath $log)) { continue }
    $attempts = @(Get-Content -LiteralPath $log | Where-Object { $_ } | ForEach-Object { ConvertFrom-Json -InputObject $_ })
    foreach ($task in 1..6) {
        $mine = @($attempts | Where-Object task -eq "T$task")
        $scored = @($mine | Select-Object -First 5)
        $ok = 0
        for ($i = 0; $i -lt $scored.Count; ++$i) {
            if (@($scored[$i].errors).Count -eq 0) { $ok = $i + 1; break }
        }
        $saved = Join-Path $run.FullName "T$task/slice.puck"
        $final = if ($ok) { $scored[$ok - 1].source } elseif ($scored.Count) { $scored[-1].source } else { $null }
        $flags = @()
        if (!$mine.Count) { $flags += 'no attempt' }
        if ($mine.Count -gt $(if ($ok) { $ok } else { 5 })) { $flags += "$($mine.Count) logged" }
        if ($mine.Count -and $mine[-1].source -cne $final) { $flags += 'later source differs' }
        if ((Test-Path -LiteralPath $saved) -and ([IO.File]::ReadAllText($saved) -cne $mine[-1].source.Replace("`r`n", "`n"))) { $flags += 'saved file differs' }
        [pscustomobject]@{
            run = $run.Name
            task = "T$task"
            first = if ($scored.Count) { @($scored[0].errors).Count } else { $null }
            codes = if ($scored.Count) { (@($scored[0].errors) | ForEach-Object { ($_ -split ' ')[1] }) -join ',' } else { '' }
            ok = if ($ok) { $ok } else { 'never' }
            spent = if ($ok) { $ok } else { $scored.Count }
            flags = $flags -join '; '
        }
    }
}
