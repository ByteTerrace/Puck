# Exercise the same folder command as the trials, including its exit code and diagnostic format.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$checker = Join-Path $PSScriptRoot 'bin/Release/net11.0/Syntax.dll'
$root = Split-Path $PSScriptRoot
$temp = Join-Path $PSScriptRoot "obj/laws-$([guid]::NewGuid())"
$outside = Join-Path ([IO.Path]::GetTempPath()) "puck-syntax-laws-$([guid]::NewGuid())"

function Test-Snapshot($form, $task, $source, $law, $code = '', $fix = '') {
    $folder = Join-Path $temp "T$task"
    [void][IO.Directory]::CreateDirectory($folder)
    [IO.File]::WriteAllText((Join-Path $folder 'slice.puck'), $source)
    $lines = @(dotnet $checker $form $folder)
    $exitCode = $LASTEXITCODE
    $why = "$form T$task $law (exit $exitCode) $($lines -join ' / ')"
    if (!$code) {
        if ($exitCode -ne 0 -or $lines.Count -ne 1 -or $lines[0] -cne 'ok') { throw $why }
        return
    }
    if ($exitCode -ne 1 -or !($lines -match " $code ")) { throw $why }
    foreach ($line in $lines) {
        if ($line -cnotmatch '^slice\.puck:\d+:\d+: [A-Z]+ .+ fix \d+:\d+-\d+:\d+ = ".*"$') { throw $why }
    }
    if ($fix -and !(($lines -match " $code ") -match "fix .+ = .*${fix}")) { throw $why }
    if ($law.StartsWith('repair ')) {
        if ($lines.Count -ne 1 -or $lines[0] -notmatch ' fix (\d+):(\d+)-(\d+):(\d+) = (".*")$') { throw $why }
        $parts = $source.Split([char]10)
        $start = [int]$Matches[2] - 1
        $end = [int]$Matches[4] - 1
        for ($i = 1; $i -lt [int]$Matches[3]; ++$i) {
            $width = $parts[$i - 1].Length + 1
            if ($i -lt [int]$Matches[1]) { $start += $width }
            $end += $width
        }
        $text = ConvertFrom-Json -InputObject $Matches[5]
        $corrected = $source.Remove($start, $end - $start).Insert($start, $text)
        Test-Snapshot $form $task $corrected "applied $law"
    }
}

function Test-Edit($task, $before, $after, $code, $fix = '') {
    if (!$examples[$task].Contains($before)) { throw "stale mutation $form $before" }
    Test-Snapshot $form $task ($examples[$task].Replace($before, $after)) "$before => $after" $code $fix
}

$words = @()
$bytes = @()
foreach ($form in 'a','b','c') {
    $page = Get-Content -Raw (Join-Path $root "form-$form.md")
    $words += ($page | Measure-Object -Word).Words
    $bytes += [Text.Encoding]::UTF8.GetByteCount($page)
    $blocks = [regex]::Matches($page, '(?s)\x60{3}puck\r?\n(.*?)\r?\n\x60{3}')
    if ($blocks.Count -ne 3) { throw "example count in $form" }
    $examples = @{}
    foreach ($task in 1..6) {
        $examples[$task] = Get-Content -Raw (Join-Path $root "reference/$form/T$task/slice.puck")
        Test-Snapshot $form $task $examples[$task] 'reference'
    }

    # Adapt only names in the local and peer examples to meet the task's required declarations.
    $lift = $blocks[0].Groups[1].Value
    $sample = $lift.Replace('Lift','Mover').Replace('lever','stick').Replace('stride','step').
        Replace('Hall','Zone').Replace('height','x').Replace('offset','y')
    Test-Snapshot $form 1 $sample 'page with other names, state can be left unchanged'
    if ($IsWindows) {
        # A folder inside a repository would hand the author its instructions, skills and the references.
        $refused = $false
        try { [void](& "$PSScriptRoot/stage.ps1" $form (Join-Path $temp "inside $form")) } catch { $refused = $true }
        if (!$refused -or (Test-Path -LiteralPath (Join-Path $temp "inside $form"))) { throw "$form staged inside a repository" }
        # A fixture made from the page exercises exactly the command the author will see.
        $work = & "$PSScriptRoot/stage.ps1" $form (Join-Path $outside "fixture $form")
        if ((Get-ChildItem -Force -LiteralPath $work).Count -ne 3) { throw "unexpected fixture files" }
        Push-Location -LiteralPath $work
        try {
            [void][IO.Directory]::CreateDirectory("$work/T1")
            [IO.File]::WriteAllText("$work/T1/slice.puck", $sample.Replace('Mover','Unknown'))
            $bad = @(.\check.cmd T1)
            if ($LASTEXITCODE -ne 1 -or !$bad.Count) { throw "$form wrapper accepted typo" }
            [IO.File]::WriteAllText("$work/T1/slice.puck", $sample)
            $good = .\check.cmd T1
            $log = @(Get-Content attempts.jsonl | ForEach-Object { ConvertFrom-Json -InputObject $_ })
            if ($LASTEXITCODE -ne 0 -or $good -cne 'ok' -or $log.Count -ne 2 -or
                $log[0].errors.Count -ne $bad.Count -or $log[1].errors.Count -ne 0 -or
                $log[1].source -cne $sample -or $log[1].task -cne 'T1' -or $log[1].form -cne $form) {
                throw "bad command or transcript for $form"
            }
        } finally {
            Pop-Location
        }
    }
    # Adapt the page's two-field migration to the extra coordinate and third field id in T4.
    $edit = $blocks[1].Groups[1].Value.Replace('height','x').Replace('offset','travel').
        Replace('#2','#3').Replace('@id(2)','@id(3)')
    $declaration, $migration = $edit -split '\r?\n', 2
    $separator = if ($form -eq 'c') { ', ' } else { ' ' }
    $migration = $migration.Replace('x = old.x', "x = old.x$separator" + 'y = old.y')
    $updated = $examples[4] -replace '(?m)^.*travel.*:.* = 0\.25.*$', $declaration
    $updated = $updated -replace '(?s)migrate [^}]+\}', $migration
    Test-Snapshot $form 4 $updated 'narrowing and migration from page'
    $worlds = $blocks[2].Groups[1].Value.Replace('Lift','Mover').Replace('lever','stick').
        Replace('Pilot','Player').Replace('Hall','Zone').Replace('drive','intent').Replace('link','visitor')
    $peer = $examples[6].Substring(0, $examples[6].IndexOf('world Player')) + $worlds
    Test-Snapshot $form 6 $peer 'peer worlds from page'

    Test-Edit 1 'Mover' 'Other' NAME 'Mover'
    Test-Edit 1 'step' 'pace' NAME 'step'
    Test-Edit 1 'stick' 'pad2' NAME 'stick'
    Test-Edit 1 'Zone' 'Here' NAME 'Zone'
    Test-Snapshot $form 1 ($examples[1].Replace('Zone','Here')) 'repair world name' NAME
    Test-Snapshot $form 4 ($examples[4] -replace ' *y = old\.y,?', '') 'repair missing migration field' COVER
    Test-Snapshot $form 1 ($examples[1].Replace('fragment','pixel')) 'repair fragment' SYNTAX
    $floating = [regex]::new('0\.8(fx|m)?,').Replace($examples[1], '0.8f,', 1)
    Test-Snapshot $form 1 $floating 'repair float' FLOAT
    Test-Snapshot $form 1 ($examples[1].Replace('corner(i)','corner(missing)')) 'repair vertex parameter' NAME
    Test-Edit 1 'vertex(' 'vertex[' SYNTAX '\('
    Test-Edit 1 'fragment' 'pixel' SYNTAX 'fragment'
    Test-Edit 1 'push' 'pushed' SYNTAX 'push'
    Test-Edit 1 'budget {' 'cost {' SYNTAX 'budget'
    Test-Edit 1 'clamp(' 'clamp(,' SYNTAX
    Test-Edit 1 'corner(i)' 'corner(unknown)' NAME 'i'
    Test-Snapshot $form 1 ($examples[1].Replace('* step', '* f32(step)')) 'float conversion' FLOAT
    Test-Edit 1 '0.02' '0.03' '' # Changing the value is for the judge.
    Test-Edit 4 'x = old.x' 'x = old.ghost' NAME
    Test-Edit 4 'travel = narrow(old.travel)' 'x = old.x' COVER 'travel'
    Test-Edit 4 'narrow(old.travel)' 'f32(old.travel)' FLOAT
    Test-Edit 4 'narrow(old.travel)' 'narrow(old.x)' '' # Well formed, loses data.
    Test-Edit 4 'narrow(old.travel)' 'old.travel' TYPE 'narrow'
    Test-Edit 6 'Player.intent' 'Player.typo' NAME 'intent'
    Test-Edit 6 'visitor' 'wrong' NAME 'visitor'
    Test-Edit 6 'east' 'wrong' NAME 'east'
    Test-Snapshot $form 1 ($examples[1] + ' garbage') 'unconsumed tokens' SYNTAX
    Test-Snapshot $form 4 $examples[3] 'no migration' COVER
    Test-Snapshot $form 3 $examples[2] 'missing new field' NAME 'travel'
    Test-Snapshot $form 6 $examples[5] 'missing player' NAME 'Player'
    Test-Snapshot $form 1 '' 'empty file' SYNTAX
    Test-Edit 4 'wide(' '(' TYPE 'wide' # Arithmetic on narrow state.
    switch ($form) {
        a {
            Test-Edit 5 ' from x' '' '' # Missing rename lineage is judged across snapshots.
            Test-Edit 1 'x = clamp' 'stick.x = clamp' WRITE
            Test-Edit 1 '0.8, 0.8' '0.8, 0.8f' FLOAT '0.8'
            Test-Edit 1 'x: fixed = 0' 'x: fixed' DEFAULT
            Test-Edit 1 'stick.x' 'stick.w' NAME
            Test-Edit 4 '  y = old.y' '' COVER 'y'
            Test-Edit 6 'stick = visitor' 'stick = pad' NAME 'visitor'
            Test-Edit 1 'x: fixed = 0' 'x: fixed = 0 x: fixed = 0' NAME
            Test-Edit 1 'x: fixed = 0' 'x: fixed32 = 0' TYPE 'fixed'
            Test-Edit 1 'rate 60' 'rate 60.5' LITERAL '60'
            Test-Edit 4 '  y = old.y' "  y = old.y`n  y = old.y" COVER
        }
        b {
            Test-Edit 5 'east#1' 'east#9' ''
            Test-Edit 1 'x = clamp' 'stick = clamp' WRITE
            Test-Edit 1 '0.8fx, 0.8fx' '0.8fx, 0.8f' FLOAT '0.8fx'
            Test-Edit 1 'x#1: fx = 0fx' 'x#1: fx' DEFAULT
            Test-Edit 1 'x#1: fx' 'x: fx' TAG
            Test-Edit 1 'y#2' 'y#1' TAG
            Test-Edit 1 'prev(x, y)' 'prev(y)' ACCESS 'x'
            Test-Edit 1 'read(stick)' 'read()' ACCESS 'stick'
            Test-Edit 1 'write(x, y)' 'write(x)' ACCESS 'y'
            Test-Edit 1 'read(point)' 'read(wrong)' ACCESS 'point'
            Test-Edit 1 '0.02fx' '0.02' LITERAL '0.02fx'
            Test-Edit 4 '    y = old.y' '' COVER 'y'
            Test-Edit 6 'bind visitor' 'bind pad' NAME 'visitor'
            # Tags sit where Codex's design puts them, never on the module, constants, worlds, seats or push fields.
            Test-Edit 1 'module Mover {' 'module Mover#1 {' TAG
            Test-Snapshot $form 1 ($examples[1].Replace('const step =', 'const step#1 =')) 'repair constant tag' TAG
            Test-Snapshot $form 1 ($examples[1].Replace('world Zone {', 'world Zone#1 {')) 'repair world tag' TAG
            Test-Edit 1 'seat pad:' 'seat pad#1:' TAG
            Test-Edit 1 'at: f32x2' 'at#1: f32x2' TAG
            Test-Snapshot $form 1 ($examples[1].Replace('command stick#1', 'command stick')) 'repair command tag' TAG
            Test-Snapshot $form 1 ($examples[1].Replace('tick move#1', 'tick move')) 'repair tick tag' TAG
            Test-Snapshot $form 1 ($examples[1].Replace('view point#1', 'view point')) 'repair view tag' TAG
            Test-Snapshot $form 1 ($examples[1].Replace('pass paint#1', 'pass paint')) 'repair pass tag' TAG
            Test-Snapshot $form 1 ($examples[1].Replace('as dot#1', 'as dot')) 'repair instance tag' TAG
            Test-Snapshot $form 6 ($examples[6].Replace('intent#1', 'intent')) 'repair export tag' TAG
            Test-Snapshot $form 6 ($examples[6].Replace('visitor#1', 'visitor')) 'repair import tag' TAG
            Test-Snapshot $form 1 ($examples[1].Replace('y#2', 'y')) 'repair state tag' TAG
            Test-Edit 1 'write(x, y) {' "write(x, y) {`n    x = prev.x" WRITE
            Test-Edit 1 'x#1: fx = 0fx' 'x#1: fx32 = 0fx32' TYPE 'fx'
            Test-Edit 1 'rate 60' 'rate 60.5' LITERAL '60'
            Test-Edit 4 '    y = old.y' "    y = old.y`n    y = old.y" COVER
        }
        c {
            Test-Edit 5 '@id(1) east' '@id(9) east' ''
            Test-Edit 1 'q48::from_q15(stick.x)' '(s.x as f32)' FLOAT
            Test-Edit 1 's.x = clamp' 'stick.x = clamp' WRITE
            Test-Edit 1 '0.8m, 0.8m' '0.8m, 0.8f' FLOAT '0.8m'
            Test-Edit 1 'x: q48<m> = 0m' 'x: q48<m>' DEFAULT
            Test-Edit 1 '@id(2)' '@id(1)' TAG
            Test-Edit 1 'mut s' 'in s' SYNTAX 'mut'
            Test-Edit 1 '@phase' '@stage' SYNTAX 'phase'
            Test-Edit 1 '0.02m' '0.02' LITERAL '0.02m'
            Test-Edit 1 'q48<m>' 'q48<s>' SYNTAX 'm'
            Test-Edit 4 '    y = old.y,' '' COVER 'y'
            Test-Edit 6 'stick = visitor' 'stick = pad' NAME 'visitor'
            Test-Edit 1 'x: q48<m> = 0m' 'x: q16<m> = 0m' TYPE 'q48'
            Test-Edit 1 'rate: 60 Hz' 'rate: 60.5 Hz' LITERAL '60'
            Test-Edit 4 'y = old.y,' 'y = old.y, y = old.y,' COVER
            Test-Snapshot $form 1 ($examples[1].Replace('@id(2) ', '')) 'repair state id' TAG
        }
    }
    Write-Output "$form passed references T1-T6, page and planted errors"
}
foreach ($metric in $words,$bytes) {
    $spread = $metric | Measure-Object -Minimum -Maximum
    if ($spread.Maximum -gt 1.1 * $spread.Minimum) { throw "unequal pages $metric" }
}
Remove-Item -Recurse -Force -LiteralPath $outside
Write-Output "Three examples each. Words $words. Bytes $bytes."
