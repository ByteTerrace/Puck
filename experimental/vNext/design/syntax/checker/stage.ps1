# Stage one isolated Windows folder. No agent is launched.
param(
    [Parameter(Mandatory)][ValidateSet('a','b','c')][string]$Form,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference = 'Stop'
$Form = $Form.ToLowerInvariant()
$root = Split-Path $PSScriptRoot
$release = Join-Path $PSScriptRoot 'bin/Release/net11.0'
$files = 'Syntax.dll','Syntax.deps.json','Syntax.runtimeconfig.json'
foreach ($name in $files) {
    if (!(Test-Path -LiteralPath "$release/$name")) { throw 'Build Syntax.csproj in Release first.' }
}
# Inside a repository an author's CLI would load its instructions and skills and could read the references.
$ancestor = [IO.Path]::GetFullPath($Destination)
while (!(Test-Path -LiteralPath $ancestor)) { $ancestor = Split-Path $ancestor }
$null = git -C $ancestor rev-parse --git-dir 2>&1
if ($LASTEXITCODE -eq 0) { throw "Stage outside every git repository: $ancestor is in one." }
# New-Item without Force refuses to reuse another run's directory or log.
$parent = (New-Item -ItemType Directory -Path $Destination).FullName
$tool = (New-Item -ItemType Directory -Path "$parent/tool").FullName
$work = (New-Item -ItemType Directory -Path "$parent/work").FullName
foreach ($name in $files) {
    Copy-Item -LiteralPath "$release/$name" -Destination $tool
}
Copy-Item -LiteralPath "$root/form-$Form.md" -Destination "$work/page.md"
Copy-Item -LiteralPath "$root/tasks.md" -Destination $work
$command = '@dotnet "%~dp0..\tool\Syntax.dll" ' + $Form + ' "%~1" "%~dp0attempts.jsonl"'
[IO.File]::WriteAllText("$work/check.cmd", $command + [Environment]::NewLine)
Write-Output $work
