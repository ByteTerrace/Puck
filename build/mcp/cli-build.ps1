#Requires -Version 7.0
# Locates a checkout's completed, current Release build of src/Puck.Cli and the main checkout behind a worktree.
# Dot-sourced by build/mcp/puck-mcp.ps1.

# What src/Puck.Cli builds from: every project under src and build, and the repository-wide build inputs.
$script:CliBuildInputs = @('src', 'build', 'lib', 'Directory.Build.props', 'Directory.Build.targets', 'global.json', 'nuget.config', '.editorconfig')

# Resolves the checkout's TargetFramework from Directory.Build.props, or falls back to discovering bin/Release/net*.
function Get-CliTargetFramework([string] $checkout) {
    $props = Join-Path $checkout 'Directory.Build.props'
    if (Test-Path -LiteralPath $props) {
        $text = Get-Content -LiteralPath $props -Raw -ErrorAction SilentlyContinue
        if ($text -match '<TargetFramework>\s*([^<\s]+)\s*</TargetFramework>') {
            return $Matches[1]
        }
    }
    $releaseRoot = Join-Path $checkout 'src/Puck.Cli/bin/Release'
    if (Test-Path -LiteralPath $releaseRoot) {
        $candidate = Get-ChildItem -LiteralPath $releaseRoot -Directory -Filter 'net*' -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending |
            Select-Object -First 1
        if ($candidate) { return $candidate.Name }
    }
    return 'net11.0'
}

# Reads the stamped Puck.SourceRevision from Puck.Cli.runtimeconfig.json, or $null when absent.
function Get-CliBuildRevision([string] $buildDir) {
    $runtimeConfig = Join-Path $buildDir 'Puck.Cli.runtimeconfig.json'
    if (-not (Test-Path -LiteralPath $runtimeConfig)) { return $null }
    try {
        $json = Get-Content -LiteralPath $runtimeConfig -Raw | ConvertFrom-Json -ErrorAction Stop
        $rev = $json.runtimeOptions.configProperties.'Puck.SourceRevision'
        if ($rev -is [string] -and $rev.Length -gt 0) { return $rev }
    } catch { }
    return $null
}

# Returns the checkout's Release build directory of src/Puck.Cli when a completed build exists AND its stamped
# Puck.SourceRevision matches the checkout's current HEAD (or git is unavailable).
function Get-CliBuild([string] $checkout, [switch] $AllowStaleHead) {
    $tfm = Get-CliTargetFramework $checkout
    $build = Join-Path $checkout "src/Puck.Cli/bin/Release/$tfm"
    if (-not ((Test-Path -LiteralPath (Join-Path $build 'Puck.Cli.dll')) -and (Test-Path -LiteralPath (Join-Path $build 'puck-build-ready')))) {
        return $null
    }
    if (-not $AllowStaleHead) {
        $head = (& git -C $checkout rev-parse HEAD 2>$null | Select-Object -First 1)
        if (($LASTEXITCODE -eq 0) -and $head) {
            $builtRev = Get-CliBuildRevision $build
            if (($null -ne $builtRev) -and ($builtRev -cne $head.Trim())) {
                return $null
            }
        }
    }
    return $build
}

# Returns why the main checkout's build cannot stand in for the asking checkout's, or $null when it can: both hold the
# same committed build inputs with nothing changed or untracked under them, and the main checkout's build is stamped
# for its current HEAD.
function Get-MainBuildRefusal([string] $root, [string] $main, [string] $build) {
    $mine = & git -C $root ls-tree HEAD -- @script:CliBuildInputs 2>$null
    if ($LASTEXITCODE -ne 0) { return "git could not read this checkout's HEAD" }
    $theirs = & git -C $main ls-tree HEAD -- @script:CliBuildInputs 2>$null
    if ($LASTEXITCODE -ne 0) { return "git could not read the main checkout's HEAD" }
    if ((@($mine) -join "`n") -cne (@($theirs) -join "`n")) { return 'its committed sources differ from this checkout''s' }
    foreach ($checkout in @($root, $main)) {
        $changed = & git --no-optional-locks -C $checkout status --porcelain --untracked-files=all -- @script:CliBuildInputs 2>$null
        if (($LASTEXITCODE -ne 0) -or $changed) { return "$checkout has uncommitted source changes" }
    }
    $mainHead = (& git -C $main rev-parse HEAD 2>$null | Select-Object -First 1)
    if (($LASTEXITCODE -ne 0) -or -not $mainHead) { return 'git could not read the main checkout''s HEAD revision' }
    $builtRev = Get-CliBuildRevision $build
    if (-not $builtRev) { return 'its build has no Puck.SourceRevision stamp' }
    if ($builtRev -cne $mainHead.Trim()) { return 'its build was stamped for a different HEAD' }
    return $null
}

# Returns the main checkout (the parent of git's common directory) of the checkout holding $directory, or $null.
function Get-MainCheckout([string] $directory) {
    $common = & git -C $directory rev-parse --path-format=absolute --git-common-dir 2>$null
    if (($LASTEXITCODE -ne 0) -or -not $common) { return $null }
    return (Resolve-Path -LiteralPath (Split-Path -Parent $common)).Path
}
