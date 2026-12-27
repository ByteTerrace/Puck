# From the checkout root. The console answer rows differ. The complete Flight digest must agree.
$ErrorActionPreference = 'Stop'
$folder = 'out/moon-lenses-' + [guid]::NewGuid().ToString('N')
foreach ($mode in 0..3) {
    # One operation keeps each read on its intended tick. The pilot is in a wait at each of the first two burns.
    $script = "resume at(1, moon.lens(mode = $mode)) pause Look.mode"
    # A step is one tick of the fastest world, and `echo` has four for each of the lander.
    foreach ($delta in 309,110,31,77,258,90,599) {
        $script += " step($(4 * $delta)) moon.digest"
    }
    $script += ' moon.wrong'
    $result = @($script, 'quit') | bootstrap/seed/puckc.exe run worlds/moon --fresh --out "$folder/$mode" --seed 7 --headless --paused --console --json |
        Where-Object { $_.StartsWith('{') } | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $result[0].status -ne 'completed') { throw "Console failed for lens $mode" }
    $lines = $result[0].lines
    if ($lines[3].value -ne $mode -or $lines[-1].value.count -ne 0) { throw "Lens $mode or flight check failed" }
    $trace = @($lines | Where-Object says -eq 'moon.digest' | ForEach-Object { "$($_.tick)=$($_.value.value)" })
    if ($trace.Count -ne 7) { throw "Missing digest for lens $mode" }
    if ($mode -eq 0) { $reference = $trace }
    if (Compare-Object $reference $trace) { throw "Lens $mode changed the flight at $trace instead of $reference" }
}
Write-Output "All four lenses agree at $reference"
