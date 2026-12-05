#Requires -Version 7.0
# no-tracked-write: the permission checks hold a shell write to a tracked file for the owner's approval, so a command
# that would write one is refused here with the form that passes, for the lead and a lane alike. A write is:
#
# - an output redirection (`>`, `>>`, `&>`, PowerShell's `>`), and the content writers `tee`, `Tee-Object`,
#   `Set-Content`, `Add-Content`, `Out-File`, `Export-Csv`, `Export-Clixml`, `sed -i` and `perl -i`;
# - an interpreter (`python`, `node`, `bun`, `deno`) whose program, read from a heredoc or its inline argument, opens a
#   path for writing: `open(p, 'w')`, `Path(p).write_text`, `fs.writeFileSync(p, ...)`. The path is a string literal,
#   or a name the same program assigns one to. A path built at run time is not seen, nor is a script file.
#
# A target is tracked when it lies inside a git work tree and git does not ignore it (a new file in docs/ counts, so a
# document is never written by a shell); anything outside every work tree and every git-ignored path (.claude/scratch/,
# .tmp/, bin/, obj/) is free to write. A target known only at run time abstains. The file command targets come from
# read-only-agent.ps1's Get-ReadOnlyWriteTargets.

$script:TrackedWriteContentWriters = @('tee', 'tee-object', 'set-content', 'sc', 'add-content', 'ac', 'out-file', 'export-csv', 'export-clixml', 'sed', 'perl')
$script:TrackedWriteInterpreter = '^(python[0-9.]*|py|node|nodejs|bun|deno)$'
$script:TrackedWriteRoots = @{}

# An interpreter's literal or backticked string, and the name a variable is assigned one under.
$script:TrackedWriteLiteral = '(?:''(?<q1>[^''\r\n]+)''|"(?<q2>[^"\r\n]+)"|`(?<q3>[^`\r\n$]+)`)'
$script:TrackedWriteName = '[A-Za-z_][A-Za-z0-9_]*'

# The work tree root that holds a path: the nearest existing directory's `git rev-parse --show-toplevel`, or $null.
function Get-TrackedWriteRoot {
    param([string] $Path)
    $directory = Split-Path -Parent $Path
    while ($directory -and -not (Test-Path -LiteralPath $directory -PathType Container)) { $directory = Split-Path -Parent $directory }
    if (-not $directory) { return $null }
    if (-not $script:TrackedWriteRoots.ContainsKey($directory)) {
        $read = Invoke-PolicyGit $directory @() @('rev-parse', '--show-toplevel')
        $script:TrackedWriteRoots[$directory] = ($read.Code -eq 0 -and $read.Out.Trim()) ? $read.Out.Trim().Replace('\', '/').TrimEnd('/') : $null
    }
    return $script:TrackedWriteRoots[$directory]
}

# True when a write to $Value would change a tracked file or add an untracked, non-ignored one.
function Test-TrackedWriteTarget {
    param([string] $Value, [bool] $Dynamic, [string] $Cwd)
    if ($Dynamic -or $Value.ToLowerInvariant() -in $script:ReadOnlyDevices -or $Value.StartsWith('/tmp/')) { return $false }
    $path = Resolve-PolicyPath $Value $Cwd
    if (-not $path) { return $false }
    $root = Get-TrackedWriteRoot $path
    if (-not $root) { return $false }
    $relative = $path.Replace('\', '/')
    if (-not $relative.StartsWith("$root/", [StringComparison]::OrdinalIgnoreCase)) { return $false }
    $relative = $relative.Substring($root.Length + 1)
    if ($relative -eq '.git' -or $relative.StartsWith('.git/')) { return $false }
    $ignored = Invoke-PolicyGit $root @() @('check-ignore', '-q', '--', $relative)
    return $ignored.Code -eq 1
}

# The paths an interpreter's program opens for writing: @{ Value; Dynamic = $false } each.
function Get-InterpreterWriteTargets {
    param($Invocation)
    $program = (@($Invocation.Stdin?.Text) + @($Invocation.Argv | Select-Object -Skip 1)) -join "`n"
    if ($program -notmatch 'open\(|write_text|write_bytes|writeFile|appendFile|createWriteStream|truncate') { return @() }
    $literal = $script:TrackedWriteLiteral
    $name = $script:TrackedWriteName
    $text = { param($m) $m.Groups['q1'].Success ? $m.Groups['q1'].Value : ($m.Groups['q2'].Success ? $m.Groups['q2'].Value : $m.Groups['q3'].Value) }
    $names = @{}
    foreach ($m in [regex]::Matches($program, "(?<n>\b$name)\s*=\s*(?:(?:pathlib\.)?Path\(\s*)?$literal")) { $names[$m.Groups['n'].Value] = & $text $m }
    $calls = @(
        # Python: open(target, 'w'), Path(target).write_text(...), name.write_text(...) for a name bound to a Path.
        "\bopen\(\s*(?:$literal|(?<v>$name))\s*,\s*(?:mode\s*=\s*)?['`"][^'`"]*[wax+][^'`"]*['`"]"
        "\bPath\(\s*(?:$literal|(?<v>$name))\s*\)\.write_(?:text|bytes)\("
        "\b(?<v>$name)\.write_(?:text|bytes)\("
        # Node and its kin: fs.writeFileSync(target, ...) and its relatives.
        "\b(?:writeFileSync|writeFile|appendFileSync|appendFile|createWriteStream|truncateSync)\(\s*(?:$literal|(?<v>$name))"
    )
    foreach ($call in $calls) {
        foreach ($m in [regex]::Matches($program, $call)) {
            $value = $m.Groups['v'].Success ? $names[$m.Groups['v'].Value] : (& $text $m)
            if ($value) { [pscustomobject]@{ Value = $value; Dynamic = $false } }
        }
    }
}

function Test-NoTrackedWritePolicy {
    param([hashtable] $Context, $Invocation)
    $targets = [Collections.Generic.List[object]]::new()
    foreach ($target in @($Invocation.Writes)) { $targets.Add(@{ Target = $target; By = 'a redirection' }) }
    $name = $Invocation.Name.ToLowerInvariant()
    if ($name -in $script:TrackedWriteContentWriters) {
        foreach ($target in @(Get-ReadOnlyWriteTargets $Invocation)) { if ($target) { $targets.Add(@{ Target = $target; By = $Invocation.Name }) } }
    } elseif ($name -match $script:TrackedWriteInterpreter) {
        foreach ($target in @(Get-InterpreterWriteTargets $Invocation)) { $targets.Add(@{ Target = $target; By = "a $($Invocation.Name) program" }) }
    }
    foreach ($entry in $targets) {
        if (Test-TrackedWriteTarget $entry.Target.Value $entry.Target.Dynamic $Invocation.Cwd) {
            return New-PolicyDecision 'deny' "A shell write to a tracked file ($($entry.By) writing $($entry.Target.Value)) is held for approval by the permission checks: $($Invocation.Text). Change the file with the edit tool (Edit or Write, apply_patch for Codex, the editor for Antigravity). A scratch output goes under .claude/scratch/, which git ignores, and a generated file is written by the tool that owns it."
        }
    }
}
