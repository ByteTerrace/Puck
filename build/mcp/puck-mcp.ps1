#Requires -Version 7.0
# Launches the completed checkout build through the local signed development release channel and application stub.
# The persistent MCP front follows activated builds while previous workers retain their owned Worlds.
$ErrorActionPreference = 'Stop'

. "$PSScriptRoot/cli-build.ps1"

function Write-Note([string] $message) {
    [Console]::Error.WriteLine("puck-mcp: $message")
}

$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$source = $root
$build = Get-CliBuild $root

if ($null -eq $build) {
    $main = Get-MainCheckout $root
    if ($main -and ($main -ne $root)) {
        $mainBuild = Get-CliBuild $main
        if ($null -ne $mainBuild) {
            $refusal = Get-MainBuildRefusal $root $main $mainBuild
            if ($null -eq $refusal) {
                $build = $mainBuild
                $source = $main
                Write-Note "this worktree has no current Release build of src/Puck.Cli; using the main checkout's at $build, built from the same sources."
            } else {
                Write-Note "this worktree has no current Release build of src/Puck.Cli, and the main checkout's is not used: $refusal."
            }
        }
    }
}

if ($null -eq $build) {
    # One build at a time per checkout: several clients (Claude Code, Codex, Antigravity, VS Code) can start at once.
    $key = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($root.ToLowerInvariant()))).Substring(0, 16)
    $mutex = [System.Threading.Mutex]::new($false, "Global\puck-mcp-build-$key")
    $acquired = $false
    try {
        try {
            $acquired = $mutex.WaitOne([TimeSpan]::FromMinutes(10))
        } catch [System.Threading.AbandonedMutexException] {
            $acquired = $true
        }
        if (-not $acquired) {
            Write-Note "timed out waiting 10 minutes for another src/Puck.Cli build in $root."
            exit 1
        }
        $build = Get-CliBuild $root
        if ($null -eq $build) {
            Write-Note "no current Release build of src/Puck.Cli in $root; building it."
            & dotnet build (Join-Path $root 'src/Puck.Cli/Puck.Cli.csproj') -c Release -nodeReuse:false 2>&1 | ForEach-Object { [Console]::Error.WriteLine($_) }
            $build = Get-CliBuild $root
            if (($LASTEXITCODE -ne 0) -or ($null -eq $build)) {
                Write-Note "building src/Puck.Cli failed (exit $LASTEXITCODE); fix the build and restart the server."
                exit 1
            }
        }
    } finally {
        if ($acquired) { $mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
}

# The build activates itself: `--prepare-install` installs the stub and its configuration from this build, beside the
# release record the same build writes, then publishes, verifies, stages and activates through the launcher release
# chain. The running front follows later builds the same way, so this launcher holds no install logic of its own.
$install = Join-Path $source '.claude/mcp-install'
$null = New-Item -ItemType Directory -Force -Path $install
$dll = Join-Path $build 'Puck.Cli.dll'
& dotnet $dll mcp --profile operator --prepare-install --install-root $install --build-source $build 2>&1 | ForEach-Object { [Console]::Error.WriteLine($_) }
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$stub = Join-Path $install ($IsWindows ? 'Puck.Launcher.Stub.exe' : 'Puck.Launcher.Stub')
$psi = [System.Diagnostics.ProcessStartInfo]::new($stub)
$psi.UseShellExecute = $false
foreach ($arg in @('mcp', '--profile', 'operator', '--install-root', $install, '--build-source', $build, '--checkout', $source) + @($args)) {
    [void] $psi.ArgumentList.Add([string]$arg)
}
$process = [System.Diagnostics.Process]::Start($psi)
$process.WaitForExit()
exit $process.ExitCode
