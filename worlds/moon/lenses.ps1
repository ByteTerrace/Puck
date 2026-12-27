# From the checkout root. The console answer rows differ. The complete Flight digest must agree.
$ErrorActionPreference = 'Stop'
$folder = 'out/moon-lenses-' + [guid]::NewGuid().ToString('N')
foreach ($mode in 'none','carries','paths','tape') {
    # One operation keeps each read on its intended tick. The pilot is in a wait at each of the first two burns.
    $script = "resume at(1, moon.show(view = .$mode)) pause Look.mode"
    foreach ($delta in 309,110,31,77,258,90,599) {
        $script += " step($delta) moon.digest"
    }
    $script += ' moon.wrong twin.report'
    $result = @($script, 'quit') | bootstrap/seed/puckc.exe run worlds/moon --fresh --out "$folder/$mode" --seed 7 --headless --paused --console --json |
        Where-Object { $_.StartsWith('{') } | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $result[0].status -ne 'completed') { throw "Console failed for lens $mode" }
    $lines = $result[0].lines
    if ($lines[3].value -ne $mode -or $lines[-2].value.count -ne 0 -or $lines[-1].value.checks -lt 1000 -or $lines[-1].value.wrong.count -ne 0) { throw "Lens $mode or flight check failed" }
    $trace = @($lines | Where-Object says -eq 'moon.digest' | ForEach-Object { "$($_.tick)=$($_.value.value)" })
    if ($trace.Count -ne 7 -or $trace -match '=$') { throw "Missing digest for lens $mode" }
    if ($mode -eq 'none') { $reference = $trace }
    if (Compare-Object $reference $trace) { throw "Lens $mode changed the flight at $trace instead of $reference" }
}
Write-Output "All four lenses agree at $reference"
