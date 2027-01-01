param([Parameter(Mandatory)][string]$Compiler,[string]$Slots,[switch]$Inspect)
$ErrorActionPreference='Stop'
$watch=[Diagnostics.Stopwatch]::StartNew()
$enc=[Text.UTF8Encoding]::new($false,$true)
$plans=@{}
$files=@{}
$embedded=@{}
$work='out/scopes-'+[guid]::NewGuid().ToString('N')
New-Item -ItemType Directory -Path $work | Out-Null
Write-Output "Plans in $work"
$names=git grep -l 'raw module ' -- '*.puck' spec/system.md
if ($LASTEXITCODE -ne 0) { throw 'No sources to migrate' }
foreach($file in $names) {
    $source=[IO.File]::ReadAllText($file,$enc)
    $files[$file]=$source
    # A file can also contain complete programs in multiline strings and code fences.
    foreach($example in [regex]::Matches($source,'(?ms)^(?:[^\n]*?"""|`{3})\n(.*?)(?=^(?:"""|`{3}))')) {
        $body=$example.Groups[1]
        if ($body.Value -cnotmatch '(?m)^raw module ') {continue}
        $path="$work/$($embedded.Count).puck"
        [IO.File]::WriteAllText($path,$body.Value,$enc)
        $embedded[$path]=@($file,$enc.GetByteCount($source.Substring(0,$body.Index)))
    }
}
function Read-ScopePlan([string]$Label,[string[]]$Options) {
    Write-Output "Reading $Label"
    $place=$null
    $until=[DateTime]::UtcNow.AddMinutes(25)
    while ($Slots -and !$place) {
        foreach ($name in 'machine-busy','machine-busy-2','machine-busy-3') {
            $candidate=Join-Path $Slots $name
            try { $stream=[IO.File]::Open($candidate,[IO.FileMode]::CreateNew) } catch [IO.IOException] {continue}
            $stream.Write([Text.Encoding]::ASCII.GetBytes('astra unsafe-split'))
            $stream.Close()
            $place=$candidate
            break
        }
        if (!$place -and [DateTime]::UtcNow -gt $until) {throw 'No slot within 25 minutes'}
        if (!$place) {Start-Sleep -Seconds 10}
    }
    try { & $Compiler check --scopes --cores 6 @Options > "$work/$Label.tsv" }
    finally { if ($place) {Remove-Item -LiteralPath $place} }
    if ($LASTEXITCODE -ne 0) { throw "Cannot read $Label" }
    foreach ($line in [IO.File]::ReadLines("$work/$Label.tsv")) {
        if ($line -cnotmatch '^(header|block|contract)\t(.+)\t(\d+)\t(\d+)$') {throw $line}
        $kind=$Matches[1]
        $file=$Matches[2].Replace('\','/')
        $start=[int]$Matches[3]
        $end=[int]$Matches[4]
        if ($embedded.ContainsKey($file)) {
            $owner,$offset=$embedded[$file]
            $file=$owner
            $start+=$offset
            $end+=$offset
        }
        if (!$files.ContainsKey($file)) {throw "Unexpected path $file"}
        if (!$plans.ContainsKey($file)) {$plans[$file]=@{}}
        $plans[$file]["$start-$end-$kind"]=[pscustomobject]@{Start=$start;End=$end;Kind=$kind}
    }
}
$help=& $Compiler help check
if ($LASTEXITCODE -ne 0) {throw 'Cannot list programs'}
$row=@($help | Where-Object {$_ -match '^A <name> of --program is '})
if ($row.Count -ne 1 -or $row[0] -notmatch '^A <name> of --program is (.+)\.$') {throw 'No program list'}
foreach ($name in $Matches[1] -split ', | or ') {
    Read-ScopePlan $name @('--program',$name)
}
Read-ScopePlan 'embedded' @('--each',$work)
$others=@($names | Where-Object {$_ -like '*.puck' -and !$plans.ContainsKey($_) -and $files[$_] -cmatch '(?m)^raw module '})
for ($i=0; $i -lt $others.Count; $i+=100) {
    Read-ScopePlan "cases$i" (@('--each')+$others[$i..([Math]::Min($others.Count-1,$i+99))])
}
$changed=@{}
foreach ($file in $names) {
    $source=$files[$file]
    $bytes=$enc.GetBytes($source)
    $to=[IO.MemoryStream]::new()
    $pos=0
    if ($plans.ContainsKey($file)) {
        foreach ($one in ($plans[$file].Values | Sort-Object Start,@{Expression='End';Descending=$true})) {
            if ($one.Start -lt $pos) {
                if ($one.End -gt $pos) {throw "Overlapping edits in $file"}
                continue
            }
            $to.Write($bytes,$pos,$one.Start-$pos)
            switch ($one.Kind) {
                'header' { if ($enc.GetString($bytes,$one.Start,$one.End-$one.Start).Trim() -cne 'raw') {throw "Bad header $file"} }
                'contract' { $to.Write($enc.GetBytes('unsafe ')); $to.Write($bytes,$one.Start,$one.End-$one.Start) }
                'block' { $to.Write($enc.GetBytes('unsafe { ')); $to.Write($bytes,$one.Start,$one.End-$one.Start); $to.Write($enc.GetBytes(' }')) }
            }
            $pos=$one.End
        }
    }
    $to.Write($bytes,$pos,$bytes.Length-$pos)
    $now=$enc.GetString($to.ToArray())
    $to.Dispose()
    if ($now -cmatch '(?m)^raw module ') {throw "Unprocessed declaration in $file"}
    # Single-line strings containing module headers, including fragments used by source generators.
    if ($file -like 'tests/*' -or $file -like 'tools/*') { $now=$now -creplace '("|\\n)raw module (?=[A-Z])','$1module ' }
    if ($source -cne $now) {$changed[$file]=$now}
}
if ($Inspect) {Write-Output "Planned $($changed.Count) files in $($watch.Elapsed). Plans in $work."; exit 0}
if (!$changed.Count) {throw 'No edits'}
foreach($file in $changed.Keys) {
    if ([IO.File]::ReadAllText($file,$enc) -cne $files[$file]) {throw "Changed during collection $file"}
}
foreach($file in $changed.Keys) {[IO.File]::WriteAllText($file,$changed[$file],$enc)}
Write-Output "Applied edits to $($changed.Count) files in $($watch.Elapsed). Plans in $work."
