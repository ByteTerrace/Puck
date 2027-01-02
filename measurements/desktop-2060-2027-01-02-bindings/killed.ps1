# Kills a command while it writes what it keeps, and lets two commands use one cache at once. Afterwards a check and a link with that
# cache are held against those with an empty one. From the root of a worktree:
#   pwsh -File killed.ps1 <puckc> <folder of row 32 as play.sh lays it out> <folder for its files>
# It ends only processes that it started itself, each through the handle that it got when it started it.
param([string]$P, [string]$Row, [string]$W)
$P = (Resolve-Path $P).Path; $lib = 'src/std/text'
if (Test-Path $W) { Remove-Item -Recurse -Force $W }
$W = (New-Item -ItemType Directory -Force $W).FullName
foreach ($v in 'a', 'b') { New-Item -ItemType Directory "$W/$v" | Out-Null; Copy-Item "$Row/a/*" "$W/$v"; Copy-Item "$Row/$v/*" "$W/$v" -Force }
function Get-Words([string]$verb, [string]$v, [string]$cache, [string]$exe) {
  $files = @(Get-ChildItem "$W/$v/*.puck" | ForEach-Object FullName)
  if ($verb -eq 'check') { return @('check') + $files + @($lib, '--cache-at', $cache) }
  return @('link') + $files + @('--platform', 'windows', '--out-file', $exe, '--cache-at', $cache)
}
function Start-One([string[]]$words, [string]$said) {
  return Start-Process -FilePath $P -ArgumentList $words -PassThru -NoNewWindow -RedirectStandardOutput "$said.out" -RedirectStandardError "$said.err"
}
function Get-Said([string]$verb, [string]$v, [string]$cache) {
  $exe = "$W/x.exe"; if (Test-Path $exe) { Remove-Item $exe }
  $words = Get-Words $verb $v $cache $exe
  $said = (& $P @words 2>&1 | ForEach-Object { "$_" }) -join "`n"
  $said += "`nends with $LASTEXITCODE"
  if (Test-Path $exe) { $said += "`n" + (Get-FileHash $exe).Hash }
  return $said
}
$empty = @{}
foreach ($verb in 'check', 'link') { foreach ($v in 'a', 'b') {
  $empty["$verb $v"] = Get-Said $verb $v "$W/empty-$verb-$v"
  "$verb $v with an empty cache: " + (($empty["$verb $v"] -split "`n" | Select-String '^ends with|error ') -join ' | ')
} }
function Show-Held([string]$cache) { # holds all four against the empty cache: the wrong version first, since it is the one that may not pass
  $r = foreach ($one in 'check b', 'link b', 'check a', 'link a', 'check b') { $verb, $v = $one -split ' '
    if ((Get-Said $verb $v $cache) -ceq $empty[$one]) { 'same' } else { "DIFFERS($one)" } }
  return $r -join ' '
}
"--- killed while it writes"
# The moment: a draft is there for the nth time, or the nth file was put in its place, and some turns of the loop later.
$plan = @(
  @('check', 'draft', 1, 0), @('check', 'draft', 1, 0), @('check', 'draft', 1, 0), @('check', 'draft', 1, 0), @('check', 'draft', 1, 0), @('check', 'draft', 1, 0), @('check', 'draft', 1, 0), @('check', 'draft', 1, 0), @('check', 'draft', 1, 1), @('check', 'placed', 1, 0),
  @('link', 'draft', 1, 0), @('link', 'draft', 2, 0), @('link', 'draft', 2, 0), @('link', 'draft', 1, 3), @('link', 'placed', 1, 0), @('link', 'draft', 2, 0), @('link', 'draft', 2, 3), @('link', 'placed', 2, 0)
)
$n = 0
foreach ($one in $plan) { $n++
  $verb, $what, $nth, $more = $one; $cache = "$W/killed-$n"
  # The cache has the results of the right version. The killed command has the wrong one.
  $null = Get-Said $verb 'a' $cache
  if ($verb -eq 'check') { Remove-Item "$cache/verdicts"; $null = Get-Said 'link' 'a' $cache }
  $had = @{}; foreach ($f in [IO.Directory]::GetFiles($cache)) { $had[$f] = [IO.File]::GetLastWriteTimeUtc($f).Ticks }
  $words = Get-Words $verb 'b' $cache "$W/y.exe"
  $one = Start-One $words "$W/killed-said-$n"; $null = $one.Handle
  $drafts = @{}; $at = 'ended first'; $left = $more
  while (-not $one.HasExited) {
    $hit = $false
    $now = [IO.Directory]::GetFiles($cache)
    foreach ($f in $now) { if ($f.EndsWith('.new')) { $drafts[$f] = 1 } }
    if ($what -eq 'draft') { $hit = $drafts.Count -ge $nth }
    elseif ($what -eq 'placed') { $hit = @($drafts.Keys | Where-Object { -not [IO.File]::Exists($_) }).Count -ge $nth }
    if ($hit) { if ($left -le 0) { $one.Kill(); break }; $left-- }
  }
  $one.WaitForExit(); if ($one.ExitCode -eq -1) { $at = 'killed' }
  $rest = @([IO.Directory]::GetFiles($cache) | Where-Object { $_.EndsWith('.new') } | ForEach-Object { "$([IO.Path]::GetFileName($_) -replace '^([0-9a-f]{6})[0-9a-f]+', '$1..') $((Get-Item $_).Length) bytes" })
  $came = @([IO.Directory]::GetFiles($cache) | Where-Object { -not $_.EndsWith('.new') -and $had[$_] -ne [IO.File]::GetLastWriteTimeUtc($_).Ticks }).Count
  "$n $verb, $what $nth+$more`: $at, code $($one.ExitCode), drafts left: $(if ($rest) { $rest -join ', ' } else { 'none' }), files that came or changed: $came -> $(Show-Held $cache)"
}
"--- two at once"
foreach ($n in 1..12) {
  $cache = "$W/two-$n"; $pair = @(@('check', 'check'), @('link', 'link'), @('check', 'link'))[$n % 3]
  if ($n -gt 6) { $null = Get-Said 'check' 'a' $cache }
  $x = Start-One (Get-Words $pair[0] 'a' $cache "$W/y1.exe") "$W/two-said-$n-1"; $null = $x.Handle
  $y = Start-One (Get-Words $pair[1] 'b' $cache "$W/y2.exe") "$W/two-said-$n-2"; $null = $y.Handle
  $both = -not $x.HasExited; $x.WaitForExit(); $y.WaitForExit()
  $told = @(Get-Content "$W/two-said-$n-*.err", "$W/two-said-$n-*.out" | Select-String 'could not be written|cache is wrong|puckc bug').Count
  "$n $($pair[0]) a and $($pair[1]) b, $(if ($n -gt 6) { 'a cache with a' } else { 'an empty cache' }): at once $both, codes $($x.ExitCode) $($y.ExitCode), lines on the cache $told, drafts left $(@(Get-ChildItem $cache -Filter *.new).Count) -> $(Show-Held $cache)"
}
